// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/RenderResources.h"
#include "features/AmbientOcclusion.h"
#include "features/AntiAliasing.h"
#include "features/TemporalAntiAliasing.h"
#include "features/Velocity.h"
#include "features/ExternalFeatures.h"
#include "graph/DrawSource.h"
#include "xgLog.h"
#include "xgMat4x4.h"
#include "xgShaderTypes.h"
#include "dxil.ui.textured.h"
#include "dxil.game.ui.h"
#include "spv.game.ui.h"
#include "spv.ui.textured.h"
#include <algorithm>
#include <atomic>
#include <cfloat>
#include <cmath>
#include <bit>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <set>
#include <span>
#include <type_traits>
#include "xgPointers.h"

namespace xg {

    namespace
    {
        // Ambient light of a scene-lit view without any ambient light or environment.
        constexpr uint32_t DefaultShadowResolution = 2048;
        constexpr float DefaultShadowDistance = 50.0f;
        // The shadow bias of light shadows in a world without an environment.
        constexpr float DefaultShadowBias = 0.0005f;
        constexpr float DefaultShadowNormalBias = 0.02f;
        constexpr uint32_t NoShadowLight = 0xFFFFFFFFu;

        using shaders::DrawConstants;
        using shaders::SceneLitVertex;
        using shaders::SceneTexturedConstants;

        // The per-draw constants of a surface shader (XGMaterial): params, then the bindless indices of t0..t3.
        struct MaterialConstants
        {
            float Params[MaterialParamFloats];
            uint32_t Textures[MaterialTextureSlots];
        };
        static_assert(sizeof(MaterialConstants) == 80, "MaterialConstants must match XGMaterial in surface.common.hlsli");

        // ui.textured.hlsl UIConstants: the projection, then the bindless texture index.
        struct UIConstants
        {
            float Projection[16];
            uint32_t Texture;
            uint32_t Padding[3];
        };

        class Event
        {
        public:
            Event(rhi::CommandList& commands, const char* format, ...) : _commands(commands)
            {
                char text[128];
                va_list args;
                va_start(args, format);
                std::vsnprintf(text, sizeof(text), format, args);
                va_end(args);
                _commands.BeginEvent(text);
            }
            ~Event() { _commands.EndEvent(); }
            Event(const Event&) = delete;
            Event& operator=(const Event&) = delete;

        private:
            rhi::CommandList& _commands;
        };

        void Multiply4x4(const float* a, const float* b, float* out)
        {
            for (int row = 0; row < 4; ++row)
                for (int column = 0; column < 4; ++column)
                {
                    float sum = 0.0f;
                    for (int k = 0; k < 4; ++k)
                        sum += a[row * 4 + k] * b[k * 4 + column];
                    out[row * 4 + column] = sum;
                }
        }

        void WorldRows(const float* world, float* rows)
        {
            for (int row = 0; row < 3; ++row)
                for (int k = 0; k < 4; ++k)
                    rows[row * 4 + k] = k < 3 ? world[row * 4 + k] : world[12 + row];
        }

        // One mesh with its world matrix in the draw constants (no GPU scene instance).
        void RecordDirectMesh(rhi::CommandList& commands, const RenderMesh& mesh, const float* world, const float* viewProjection, uint32_t texture)
        {
            DrawConstants constants = {};
            std::memcpy(constants.ViewProjection, viewProjection, sizeof(constants.ViewProjection));
            WorldRows(world, constants.WorldRows);
            constants.InstanceBuffer = shaders::DirectDraw;
            constants.Texture = texture;
            commands.PushConstants(&constants, sizeof(constants));
            commands.BindVertexBuffer(mesh.Vertices, 0);
            commands.BindIndexBuffer(mesh.Indices, 0, mesh.Format);
            commands.DrawIndexed(mesh.IndexCount);
        }

        // True when the mesh's bounds, placed by world, lie outside one clip plane of viewProjection (row vectors, depth 0..1).
        bool OutsideView(const RenderMesh& mesh, const float* world, const float* viewProjection)
        {
            if (!mesh.HasBounds)
                return false;
            float m[16];
            Multiply4x4(world, viewProjection, m);
            const bool curved = rg::IsCurvedShadow(viewProjection);
            const float behind = curved ? -1.0f - viewProjection[15] : 0.0f;
            uint32_t outside = 0x3Fu;
            for (int corner = 0; corner < 8 && outside != 0; ++corner)
            {
                const float p[3] = {
                    (corner & 1) ? mesh.BoundsMax[0] : mesh.BoundsMin[0],
                    (corner & 2) ? mesh.BoundsMax[1] : mesh.BoundsMin[1],
                    (corner & 4) ? mesh.BoundsMax[2] : mesh.BoundsMin[2],
                };
                float clip[4];
                for (int column = 0; column < 4; ++column)
                    clip[column] = p[0] * m[column] + p[1] * m[4 + column] + p[2] * m[8 + column] + m[12 + column];
                if (curved)
                    clip[3] = 1.0f;
                uint32_t bits = 0;
                bits |= clip[0] < -clip[3] ? 1u : 0u;
                bits |= clip[0] > clip[3] ? 2u : 0u;
                bits |= clip[1] < -clip[3] ? 4u : 0u;
                bits |= clip[1] > clip[3] ? 8u : 0u;
                bits |= clip[2] < behind ? 16u : 0u;
                bits |= clip[2] > clip[3] ? 32u : 0u;
                outside &= bits;
            }
            return outside != 0;
        }

        // The shadows a view's lit passes read: its sun shadow and the tiles of its world's point and spot lights.
        struct ViewShadows
        {
            ViewShadow Sun;
            rg::TextureRef Atlas;
            uint32_t AtlasSize = 0;
            uint32_t AtlasBlocks = rhi::InvalidBindless;
            uint32_t TileBuffer = 0;
            uint32_t TileOffset = 0;
            int32_t Tiles[shaders::MaxPassLights] = {};
            // The view's ambient occlusion, for passes that take it, and how much it also darkens lights.
            rg::TextureRef Occlusion;
            float OccludedLight = 0.0f;
        };

        // The same inside a pass (null: none), with the bindless indices of its textures.
        struct ShadowBinding
        {
            const ViewShadows* Shadows = nullptr;
            uint32_t Sun = 0;
            uint32_t Atlas = 0;
            uint32_t Occlusion = rhi::InvalidBindless;
        };

        // True when surfaces in the view are lit by its world: the scene's world lights every view that shows the scene
        // draws, a preview world lights its own views. Without lights or an environment the fixed editor light stays.
        bool ViewLit(RenderResources& resources, const RenderViewState& view)
        {
            const RenderWorld& world = resources.WorldOf(view);
            if (view.World == 0 && HasFlag(view.Flags, RenderViewFlags::HideSceneDraws))
                return false;
            return !world.Lights.empty() || world.HasEnvironment || view.Environment.Lit;
        }

        // The pass light index (ambient lights skipped, at most MaxPassLights) of world light index, or NoShadowLight.
        uint32_t PassLightIndex(const RenderWorld& world, int32_t index)
        {
            if (index < 0 || static_cast<size_t>(index) >= world.Lights.size() || world.Lights[static_cast<size_t>(index)].Type == LightType::Ambient)
                return NoShadowLight;
            uint32_t passIndex = 0;
            for (int32_t i = 0; i < index; ++i)
                if (world.Lights[static_cast<size_t>(i)].Type != LightType::Ambient)
                    ++passIndex;
            return passIndex < shaders::MaxPassLights ? passIndex : NoShadowLight;
        }

        // The view's lights, environment and shadow for surface shaders.
        void BuildPassConstants(RenderResources& resources, const RenderViewState& view, const ShadowBinding& shadow, shaders::PassConstants& pass)
        {
            pass = {};
            pass.Debug[0] = SurfaceDebugMode(view.DebugMode);
            pass.CameraPosition[0] = view.Camera.Eye.x;
            pass.CameraPosition[1] = view.Camera.Eye.y;
            pass.CameraPosition[2] = view.Camera.Eye.z;
            pass.ShadowInfo[1] = NoShadowLight;
            pass.Soft[0] = resources.SoftShadows;
            pass.Soft[1] = pass.Soft[2] = rhi::InvalidBindless;
            pass.Occlusion[0] = shadow.Occlusion;
            if (shadow.Shadows)
                std::memcpy(&pass.Occlusion[1], &shadow.Shadows->OccludedLight, sizeof(float));
            if (!ViewLit(resources, view))
                return;
            const RenderWorld& world = resources.WorldOf(view);
            pass.CameraPosition[3] = 1.0f;
            float ambient[3] = {};
            bool hasAmbient = false;
            uint32_t count = 0;
            for (const SceneLight& light : world.Lights)
            {
                if (light.Type == LightType::Ambient)
                {
                    for (int c = 0; c < 3; ++c)
                        ambient[c] += light.Color[c];
                    hasAmbient = true;
                    continue;
                }
                if (count == shaders::MaxPassLights)
                    continue;
                for (int c = 0; c < 3; ++c)
                {
                    pass.LightPosition[count][c] = light.Position[c];
                    pass.LightColor[count][c] = light.Color[c];
                    pass.LightDirection[count][c] = light.Direction[c];
                }
                pass.LightPosition[count][3] = light.Range;
                pass.LightDirection[count][3] = shadow.Shadows ? static_cast<float>(shadow.Shadows->Tiles[count]) : 0.0f;
                pass.LightColor[count][3] = static_cast<float>(static_cast<uint32_t>(light.Type));
                pass.LightSpot[count][0] = light.SpotCosOuter;
                pass.LightSpot[count][1] = 1.0f / (std::max)(light.SpotCosInner - light.SpotCosOuter, 1e-4f);
                pass.LightSpot[count][2] = resources.SoftShadows != 0 ? light.Position[3] : 0.0f;
                ++count;
            }
            pass.ShadowParams[0] = DefaultShadowBias;
            pass.ShadowParams[1] = DefaultShadowNormalBias;
            pass.ShadowParams[3] = 1.0f;
            const SceneEnvironment& shown = view.Environment.Values;
            if (view.Environment.HasAmbient)
            {
                for (int c = 0; c < 3; ++c)
                    ambient[c] += shown.Ambient[c];
                hasAmbient = true;
            }
            if ((static_cast<uint32_t>(shown.Flags) & static_cast<uint32_t>(SceneEnvironmentFlags::Fog)) != 0)
            {
                std::memcpy(pass.Fog, shown.FogColor, sizeof(pass.Fog));
                pass.FogParams[0] = shown.FogStart;
                pass.FogParams[2] = 1.0f;
            }
            if (world.HasEnvironment)
            {
                const SceneEnvironment& environment = world.Environment;
                pass.ShadowParams[0] = environment.ShadowBias;
                pass.ShadowParams[1] = environment.ShadowNormalBias;
                pass.ShadowParams[3] = environment.ShadowStrength;
            }
            for (int c = 0; c < 3; ++c)
                pass.Ambient[c] = hasAmbient ? ambient[c] : DefaultAmbientLight;
            pass.Ambient[3] = static_cast<float>(count);
            if (!shadow.Shadows)
                return;
            if (const ViewShadow& sun = shadow.Shadows->Sun; sun.Map)
            {
                std::copy_n(sun.Axes.Right, 3, pass.ShadowRight);
                std::copy_n(sun.Axes.Up, 3, pass.ShadowUp);
                std::copy_n(sun.Axes.Direction, 3, pass.ShadowForward);
                std::copy_n(sun.Center, 3, pass.ShadowCenter);
                pass.ShadowCenter[3] = static_cast<float>(sun.Count);
                std::memcpy(pass.ShadowCascades, sun.Cascades, sizeof(pass.ShadowCascades));
                pass.ShadowInfo[0] = shadow.Sun;
                pass.ShadowInfo[1] = sun.Light;
                pass.ShadowInfo[2] = sun.Size;
                pass.Soft[1] = sun.Blocks.Index;
            }
            pass.Soft[2] = shadow.Shadows->AtlasBlocks;
            pass.Soft[3] = shadow.Shadows->AtlasSize;
            pass.Debug[1] = shadow.Atlas;
            pass.Debug[2] = shadow.Shadows->TileBuffer;
            pass.Debug[3] = shadow.Shadows->TileOffset;
        }

        // Depth (0..1) of the draw's origin in the view, for the sort key.
        float ViewDepth(const float* world, const float* viewProjection)
        {
            float clip[4];
            for (int column = 0; column < 4; ++column)
                clip[column] = world[12] * viewProjection[column] + world[13] * viewProjection[4 + column] + world[14] * viewProjection[8 + column] + viewProjection[12 + column];
            return clip[3] > 1e-6f ? clip[2] / clip[3] : 0.0f;
        }

        bool EditorHidden(const SceneDraw& draw)
        {
            return (static_cast<uint32_t>(draw.Flags) & static_cast<uint32_t>(SceneDrawFlags::EditorHidden)) != 0;
        }

        // A render texture can't be sampled while its own view renders into it: those slots get the white texture.
        uint64_t SampledTexture(uint64_t texture, const RenderViewState& view)
        {
            return view.Target && texture == view.Id ? 0 : texture;
        }

        // Which scene draws a pass records: all of them (forward), only those a G-buffer can't take (the forward draws
        // of a deferred view: no shader, or one without a G-buffer stage), only the G-buffer ones, or those of View.Depth.
        enum class DrawMode : uint8_t { Forward = 0, ForwardOnly, GBuffer, Depth };

        const RenderShader* ShaderOf(RenderResources& resources, const SceneDraw& draw)
        {
            const RenderMaterial* material = resources.FindMaterial(draw.Material);
            return material ? resources.FindShader(material->Shader) : nullptr;
        }

        // Whether View.Depth draws a shader's surfaces: those with the engine's vertex stage (they have a G-buffer stage) that cut
        // nothing out. The others have no ambient occlusion in a forward view.
        bool InDepthPass(const RenderShader* shader)
        {
            return shader && shader->GBuffer && HasFlag(shader->Tags, ShaderPassTags::Forward) && HasFlag(shader->Tags, ShaderPassTags::DepthOnly);
        }

        bool InMode(RenderResources& resources, const SceneDraw& draw, DrawMode mode)
        {
            if (mode == DrawMode::Forward)
                return true;
            const RenderShader* shader = ShaderOf(resources, draw);
            if (mode == DrawMode::Depth)
                return InDepthPass(shader);
            const bool gbuffer = shader && shader->GBuffer && HasFlag(shader->Tags, ShaderPassTags::Forward);
            return (mode == DrawMode::GBuffer) == gbuffer;
        }

        // Scratch of the draw sort, one per thread, since passes record on several threads.
        struct DrawScratch
        {
            std::vector<rg::DrawItem> Items;
            std::vector<rg::DrawItem> Sort;
            std::vector<rg::DrawBatch> Batches;
        };

        DrawScratch& ThreadDrawScratch()
        {
            thread_local DrawScratch _scratch;
            return _scratch;
        }

        // A view's drawn and culled counts, which passes recording on several threads add to.
        void CountDraws(RenderViewState& view, uint32_t drawn, uint32_t culled)
        {
            std::atomic_ref<uint32_t>(view.Drawn).fetch_add(drawn, std::memory_order_relaxed);
            std::atomic_ref<uint32_t>(view.Culled).fetch_add(culled, std::memory_order_relaxed);
        }

        // Mesh draw calls and the instances they drew.
        void CountCalls(const DrawCounts& view, uint32_t calls, uint32_t instances)
        {
            std::atomic_ref<uint32_t>(view.DrawCalls).fetch_add(calls, std::memory_order_relaxed);
            std::atomic_ref<uint32_t>(view.DrawInstances).fetch_add(instances, std::memory_order_relaxed);
        }

        // A list the GPU culled, inside a pass's execute (no buffers: cull on the CPU).
        struct CulledDraws
        {
            rhi::BufferHandle Work;
            rhi::BufferHandle Arguments;
            uint64_t Key = 0;
            bool Late = false;
            // Set when some of its bins are drawn by meshlet.
            rhi::BufferHandle MeshletIndices;
            rhi::BufferHandle MeshletArguments;
        };

        // A list of scene draws, the GPU scene holding one instance per draw (same order) and its GPU culling results.
        struct DrawList
        {
            const std::vector<SceneDraw>& Draws;
            const rg::GpuScene& Instances;
            CulledDraws Culled;
        };

        // How a pass sorts a draw: not at all (Take false), else by pipeline and material slot.
        struct DrawClass
        {
            bool Take = false;
            uint64_t Pipeline = 0;
            uint64_t Material = 0;
        };

        // The draws to record (this thread's DrawScratch::Items): those classify takes, culled against the view and
        // sorted by pipeline, material, mesh and depth.
        template <typename Classify>
        const std::vector<rg::DrawItem>& CollectDraws(RenderResources& resources, const std::vector<SceneDraw>& draws, const float* viewProjection,
            bool skipEditorHidden, Classify&& classify, uint32_t& drawn, uint32_t& culled)
        {
            DrawScratch& scratch = ThreadDrawScratch();
            std::vector<rg::DrawItem>& items = scratch.Items;
            items.clear();
            for (uint32_t i = 0; i < draws.size(); ++i)
            {
                const SceneDraw& draw = draws[i];
                if (skipEditorHidden && EditorHidden(draw))
                    continue;
                const RenderMesh* mesh = resources.FindMesh(draw.Mesh);
                if (!mesh)
                    continue;
                const DrawClass sort = classify(draw);
                if (!sort.Take)
                    continue;
                if (OutsideView(*mesh, draw.World, viewProjection))
                {
                    ++culled;
                    continue;
                }
                ++drawn;
                items.push_back({ rg::MakeDrawKey(0, static_cast<uint32_t>(sort.Pipeline), static_cast<uint32_t>(sort.Material), static_cast<uint32_t>(draw.Mesh),
                    resources.ListOrder ? 0.0f : ViewDepth(draw.World, viewProjection)), i });
            }
            rg::SortDrawItems(items, scratch.Sort);
            return items;
        }

        // One batch: a single instanced draw over the GPU scene through a list of instance indices in this frame's
        // upload memory, or one direct draw per item when the GPU scene doesn't hold the list. Returns the draw calls.
        uint32_t RecordBatch(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const rg::DrawItem* items, uint32_t count,
            const float* viewProjection, uint32_t texture)
        {
            const RenderMesh& mesh = *resources.FindMesh(list.Draws[items[0].Index].Mesh);
            DrawConstants constants = {};
            std::memcpy(constants.ViewProjection, viewProjection, sizeof(constants.ViewProjection));
            constants.Texture = texture;
            commands.BindVertexBuffer(mesh.Vertices, 0);
            commands.BindIndexBuffer(mesh.Indices, 0, mesh.Format);
            rhi::TransientSlice slice;
            if (list.Instances.BufferIndex() != rhi::InvalidBindless && list.Instances.Instances() == list.Draws.size()
                && resources.Device->AllocateTransient(static_cast<uint64_t>(count) * sizeof(uint32_t), 16, slice))
            {
                const uint32_t listBuffer = resources.Device->BufferIndex(slice.Buffer);
                if (listBuffer != rhi::InvalidBindless)
                {
                    uint32_t* indices = reinterpret_cast<uint32_t*>(slice.Cpu);
                    for (uint32_t i = 0; i < count; ++i)
                        indices[i] = items[i].Index;
                    constants.InstanceBuffer = list.Instances.BufferIndex();
                    constants.ListBuffer = listBuffer;
                    constants.ListOffset = static_cast<uint32_t>(slice.Offset);
                    commands.PushConstants(&constants, sizeof(constants));
                    commands.DrawIndexed(mesh.IndexCount, 0, 0, count);
                    return 1;
                }
            }
            constants.InstanceBuffer = shaders::DirectDraw;
            for (uint32_t i = 0; i < count; ++i)
            {
                WorldRows(list.Draws[items[i].Index].World, constants.WorldRows);
                commands.PushConstants(&constants, sizeof(constants));
                commands.DrawIndexed(mesh.IndexCount);
            }
            return count;
        }

        // Records sorted items in batches of neighbours with the same mesh for which same(a, b) holds. begin(draw, texture)
        // binds what the batch's first draw needs (false skips the batch) and may set scene.lit's texture.
        template <typename Same, typename Begin>
        void RecordBatches(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const std::vector<rg::DrawItem>& items,
            const float* viewProjection, const DrawCounts& counts, Same&& same, Begin&& begin)
        {
            std::vector<rg::DrawBatch>& batches = ThreadDrawScratch().Batches;
            rg::BuildBatches(items, resources.MaxBatch, [&](const rg::DrawItem& a, const rg::DrawItem& b) {
                const SceneDraw& first = list.Draws[a.Index];
                const SceneDraw& next = list.Draws[b.Index];
                return first.Mesh == next.Mesh && same(first, next);
            }, batches);
            uint32_t calls = 0;
            uint32_t instances = 0;
            for (const rg::DrawBatch& batch : batches)
            {
                uint32_t texture = 0;
                if (!begin(list.Draws[items[batch.First].Index], texture, false))
                    continue;
                calls += RecordBatch(resources, commands, list, &items[batch.First], batch.Count, viewProjection, texture);
                instances += batch.Count;
            }
            CountCalls(counts, calls, instances);
        }

        // Records the bins of a list the GPU culled, one indirect draw each, in the order the CPU path batches them. drawn
        // and culled come from the newest results read back (every instance counts as drawn until then). A late list moves
        // its instances from culled, where the early one counted them, to drawn. A bin that can be drawn by meshlet gets both of
        // its draws (begin's last argument: by meshlet); the arguments leave one of them empty.
        template <typename Classify, typename Begin>
        void RecordBins(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const float* viewProjection, bool skipEditorHidden,
            const DrawCounts& counts, const char* event, Classify&& classify, Begin&& begin, uint32_t& drawn, uint32_t& culled)
        {
            DrawScratch& scratch = ThreadDrawScratch();
            std::vector<rg::DrawItem>& items = scratch.Items;
            items.clear();
            const std::vector<rg::InstanceBin>& bins = list.Instances.Bins();
            const rg::ReadbackStore::Result* results = resources.Readbacks ? resources.Readbacks->Latest(list.Culled.Key) : nullptr;
            const size_t known = results ? results->Data.size() / sizeof(rhi::DrawIndexedArguments) : 0;
            auto drawOf = [](const rg::InstanceBin& bin) {
                SceneDraw draw = {};
                draw.Mesh = bin.Mesh;
                draw.Material = bin.Material;
                return draw;
            };
            for (uint32_t b = 0; b < bins.size(); ++b)
            {
                const rg::InstanceBin& bin = bins[b];
                const uint32_t tested = bin.Count - (skipEditorHidden ? bin.Hidden : 0u);
                if (tested == 0 || !resources.FindMesh(bin.Mesh))
                    continue;
                const DrawClass sort = classify(drawOf(bin));
                if (!sort.Take)
                    continue;
                uint32_t visible = list.Culled.Late ? 0 : tested;
                if (b < known)
                {
                    rhi::DrawIndexedArguments arguments;
                    std::memcpy(&arguments, results->Data.data() + b * sizeof(arguments), sizeof(arguments));
                    visible = (std::min)(tested, arguments.InstanceCount);
                }
                drawn += visible;
                culled += list.Culled.Late ? 0u - visible : tested - visible;
                items.push_back({ rg::MakeDrawKey(0, static_cast<uint32_t>(sort.Pipeline), static_cast<uint32_t>(sort.Material), bin.Mesh, 0.0f), b });
            }
            rg::SortDrawItems(items, scratch.Sort);
            Event drawsEvent(commands, "%s (%u)", event, drawn);
            DrawConstants constants = {};
            std::memcpy(constants.ViewProjection, viewProjection, sizeof(constants.ViewProjection));
            constants.InstanceBuffer = list.Instances.BufferIndex();
            constants.ListBuffer = resources.Device->BufferIndex(list.Culled.Work);
            uint32_t calls = 0;
            for (const rg::DrawItem& item : items)
            {
                const rg::InstanceBin& bin = bins[item.Index];
                constants.Texture = 0;
                if (!begin(drawOf(bin), constants.Texture, false))
                    continue;
                const uint32_t meshlets = list.Culled.MeshletIndices ? list.Instances.MeshletBinOf(item.Index) : rg::GpuScene::NoMeshlets;
                const RenderMesh& mesh = *resources.FindMesh(bin.Mesh);
                constants.ListOffset = bin.First * static_cast<uint32_t>(sizeof(uint32_t));
                commands.BindVertexBuffer(mesh.Vertices, 0);
                commands.BindIndexBuffer(mesh.Indices, 0, mesh.Format);
                commands.PushConstants(&constants, sizeof(constants));
                ++calls;
                if (meshlets == rg::GpuScene::NoMeshlets)
                {
                    commands.DrawIndexedIndirect(list.Culled.Arguments, item.Index * sizeof(rhi::DrawIndexedArguments));
                    continue;
                }
                const uint64_t arguments = static_cast<uint64_t>(meshlets) * 2 * sizeof(rhi::DrawIndexedArguments);
                commands.DrawIndexedIndirect(list.Culled.MeshletArguments, arguments + sizeof(rhi::DrawIndexedArguments));
                if (!begin(drawOf(bin), constants.Texture, true))
                    continue;
                DrawConstants clusters = constants;
                clusters.ListBuffer = list.Instances.SlotBufferIndex();
                const shaders::MeshletDrawConstants draw = { mesh.MeshletIndex, mesh.MeshletVertexOffset, mesh.VertexIndex, mesh.MeshletCount };
                std::memcpy(clusters.WorldRows, &draw, sizeof(draw));
                commands.BindIndexBuffer(list.Culled.MeshletIndices, 0, IndexFormat::UInt32);
                commands.PushConstants(&clusters, sizeof(clusters));
                commands.DrawIndexedIndirect(list.Culled.MeshletArguments, arguments);
                ++calls;
            }
            CountCalls(counts, calls, drawn);
        }

        // Records what classify takes of a list: its bins when the GPU culled it, else the draws culled here and batched by
        // same(a, b). begin as in RecordBatches; event names the GPU event around the draws. cullMatrix: what to cull against, when it isn't
        // viewProjection.
        template <typename Classify, typename Same, typename Begin>
        void RecordList(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const float* viewProjection, bool skipEditorHidden,
            const DrawCounts& counts, const char* event, Classify&& classify, Same&& same, Begin&& begin, uint32_t& drawn, uint32_t& culled, const float* cullMatrix = nullptr)
        {
            if (list.Culled.Work)
            {
                RecordBins(resources, commands, list, viewProjection, skipEditorHidden, counts, event, classify, begin, drawn, culled);
                return;
            }
            const std::vector<rg::DrawItem>& items = CollectDraws(resources, list.Draws, cullMatrix ? cullMatrix : viewProjection, skipEditorHidden, classify, drawn, culled);
            Event drawsEvent(commands, "%s (%u)", event, static_cast<uint32_t>(items.size()));
            RecordBatches(resources, commands, list, items, viewProjection, counts, same, begin);
        }

        // Which pass constants a pass set last: none yet, its own, or those without ambient occlusion.
        enum class PassSet : uint8_t { None = 0, Own, Unoccluded };

        // Binds a draw's material for a forward or G-buffer pass: its surface shader with the material constants, or
        // the built-in lit pipeline with the material's first texture.
        // meshlet: with the pipelines that draw by meshlet.
        bool BeginMaterial(RenderResources& resources, rhi::CommandList& commands, const RenderMaterial* material, const RenderViewState& view,
            const ShadowBinding& shadow, bool gbuffer, bool meshlet, PassSet& passSet, rhi::PipelineHandle& bound, uint32_t& texture)
        {
            if (meshlet && view.DebugMode == RenderViewDebugMode::Meshlets)
            {
                if (bound != resources.MeshletViewPipeline)
                {
                    commands.BindPipeline(resources.MeshletViewPipeline);
                    bound = resources.MeshletViewPipeline;
                }
                return true;
            }
            const bool edges = view.DebugMode == RenderViewDebugMode::LitEdges && !gbuffer && !meshlet && resources.LitEdgesPipeline;
            const RenderShader* shader = material ? resources.FindShader(material->Shader) : nullptr;
            if (shader && (!edges || shader->Edges))
            {
                const PassSet wanted = shadow.Occlusion != rhi::InvalidBindless && !InDepthPass(shader) ? PassSet::Unoccluded : PassSet::Own;
                if (passSet != wanted)
                {
                    shaders::PassConstants pass;
                    BuildPassConstants(resources, view, shadow, pass);
                    if (wanted == PassSet::Unoccluded)
                        pass.Occlusion[0] = rhi::InvalidBindless;
                    passSet = commands.SetPassConstants(&pass, sizeof(pass)) ? wanted : PassSet::None;
                }
                const rhi::PipelineHandle pipeline = meshlet ? (gbuffer ? shader->MeshletGBuffer : shader->MeshletForward) : gbuffer ? shader->GBuffer : edges ? shader->Edges : shader->Forward;
                if (bound != pipeline)
                {
                    commands.BindPipeline(pipeline);
                    bound = pipeline;
                }
                MaterialConstants constants = {};
                std::memcpy(constants.Params, material->Params, sizeof(constants.Params));
                for (int i = 0; i < MaterialTextureSlots; ++i)
                    constants.Textures[i] = resources.TextureIndex(SampledTexture(material->Textures[i], view));
                return commands.SetConstants(&constants, sizeof(constants));
            }
            const rhi::PipelineHandle lit = meshlet ? resources.LitMeshletPipeline : edges ? resources.LitEdgesPipeline : resources.LitPipeline;
            if (bound != lit)
            {
                commands.BindPipeline(lit);
                bound = lit;
            }
            texture = resources.TextureIndex(material ? SampledTexture(material->Textures[0], view) : 0);
            return true;
        }

        // The pipeline a debug view mode draws every surface with, whatever its material (none: the materials' own).
        rhi::PipelineHandle DebugPipeline(const RenderResources& resources, RenderViewDebugMode mode)
        {
            switch (mode)
            {
            case RenderViewDebugMode::Overdraw: return resources.OverdrawPipeline;
            case RenderViewDebugMode::Wireframe: return resources.WireframePipeline;
            case RenderViewDebugMode::TextureDensity: return resources.DensityPipeline;
            default: return {};
            }
        }

        // with: draws every surface with this pipeline, whatever its material.
        void RecordSceneDraws(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const float* viewProjection, bool skipEditorHidden,
            RenderViewState& counts, const ShadowBinding& shadow, DrawMode mode = DrawMode::Forward, rhi::PipelineHandle with = {})
        {
            if (list.Draws.empty() || !resources.LitPipeline)
                return;
            const rhi::PipelineHandle debug = with ? with : mode == DrawMode::GBuffer ? rhi::PipelineHandle{} : DebugPipeline(resources, counts.DebugMode);
            const bool measure = debug && debug == resources.DensityMeasurePipeline;
            const bool density = measure || (debug && debug == resources.DensityPipeline);
            uint32_t drawn = 0;
            uint32_t culled = 0;
            rhi::PipelineHandle bound;
            PassSet passSet = PassSet::None;
            const char* event = mode == DrawMode::GBuffer ? "G-Buffer Draws" : "Scene Draws";
            RecordList(resources, commands, list, viewProjection, skipEditorHidden, counts, event, [&](const SceneDraw& draw) {
                DrawClass sort;
                if (!InMode(resources, draw, mode))
                    return sort;
                const RenderMaterial* material = resources.FindMaterial(draw.Material);
                const RenderShader* shader = material ? resources.FindShader(material->Shader) : nullptr;
                sort.Take = !shader || HasFlag(shader->Tags, ShaderPassTags::Forward);
                if (!debug)
                    sort.Pipeline = shader ? material->Shader : 0;
                if (!debug || density)
                    sort.Material = draw.Material;
                return sort;
            }, [&](const SceneDraw& a, const SceneDraw& b) { return (debug && !density) || a.Material == b.Material; }, [&](const SceneDraw& draw, uint32_t& texture, bool meshlet) {
                if (!debug)
                    return BeginMaterial(resources, commands, resources.FindMaterial(draw.Material), counts, shadow, mode == DrawMode::GBuffer, meshlet, passSet,
                        bound, texture);
                if (bound != debug)
                {
                    commands.BindPipeline(debug);
                    bound = debug;
                }
                if (!density)
                    return true;
                const RenderMaterial* material = resources.FindMaterial(draw.Material);
                MaterialConstants constants = {};
                const uint32_t own = resources.TextureIndex(material ? SampledTexture(material->Textures[0], counts) : 0);
                constants.Textures[0] = measure ? own : resources.TextureIndex(counts.DebugTexture);
                constants.Textures[1] = own;
                return commands.SetConstants(&constants, sizeof(constants));
            }, drawn, culled);
            CountDraws(counts, drawn, culled);
        }

        float ToLinear(float c)
        {
            return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
        }

        // The view's lists culled on the GPU this frame (empty ones without View.Cull).
        ViewCulls CullsOf(rg::ViewSetup& setup)
        {
            const ViewCulls* culls = setup.View.Find<ViewCulls>();
            return culls ? *culls : ViewCulls{};
        }

        // Declares what drawing a culled list reads.
        void ReadCulled(rg::PassBuilder& pass, const CulledList& list)
        {
            if (!list)
                return;
            pass.Read(list.Work, rg::BufferAccess::ShaderRead);
            pass.Read(list.Arguments, rg::BufferAccess::Indirect);
            if (!list.MeshletIndices)
                return;
            pass.Read(list.MeshletIndices, rg::BufferAccess::Index);
            pass.Read(list.MeshletArguments, rg::BufferAccess::Indirect);
        }

        CulledDraws BindCulled(rg::PassContext& context, const CulledList& list)
        {
            if (!list)
                return {};
            CulledDraws draws{ context.Buffer(list.Work), context.Buffer(list.Arguments), list.Key, list.Late };
            if (list.MeshletIndices)
            {
                draws.MeshletIndices = context.Buffer(list.MeshletIndices);
                draws.MeshletArguments = context.Buffer(list.MeshletArguments);
            }
            return draws;
        }

        // Declares the shadow maps the view's lit passes read (and its ambient occlusion, for those that take it), and returns what
        // their execute binds (null: none).
        xgSharedPtr<ViewShadows> ReadShadows(rg::ViewSetup& setup, rg::PassBuilder& pass, bool occlusion = false)
        {
            const RenderViewState& state = *setup.View.Find<ViewData>()->View;
            ViewShadows shadows;
            if (const ViewShadow* sun = setup.View.Find<ViewShadow>())
            {
                shadows.Sun = *sun;
                pass.Read(sun->Map);
                if (sun->Blocks.Buffer)
                    pass.Read(sun->Blocks.Buffer, rg::BufferAccess::ShaderRead);
            }
            if (const FrameLightShadows* lights = setup.Frame.Find<FrameLightShadows>())
                for (const LightShadowSet& set : lights->Sets)
                {
                    if (set.World != state.World || (!set.EveryView && set.SkipHidden != HasFlag(state.Flags, RenderViewFlags::HideEditorHidden)))
                        continue;
                    shadows.Atlas = lights->Atlas;
                    shadows.AtlasSize = lights->Size;
                    shadows.AtlasBlocks = lights->Blocks.Index;
                    shadows.TileBuffer = lights->Buffer;
                    shadows.TileOffset = lights->Offset;
                    std::memcpy(shadows.Tiles, set.Tiles, sizeof(shadows.Tiles));
                    pass.Read(shadows.Atlas);
                    if (lights->Blocks.Buffer)
                        pass.Read(lights->Blocks.Buffer, rg::BufferAccess::ShaderRead);
                    break;
                }
            if (const ExternalSlots* slots = occlusion ? setup.View.Find<ExternalSlots>() : nullptr)
                for (const auto& entry : slots->Entries)
                    if (entry.first == AmbientOcclusionEntry)
                        shadows.Occlusion = entry.second;
            if (shadows.Occlusion)
            {
                pass.Read(shadows.Occlusion);
                if (const ViewAmbientOcclusion* made = setup.View.Find<ViewAmbientOcclusion>(); made && made->Texture == shadows.Occlusion.Index)
                    shadows.OccludedLight = made->DirectLight;
            }
            return shadows.Sun.Map || shadows.Atlas || shadows.Occlusion ? xgMakeShared<ViewShadows>(shadows) : nullptr;
        }

        ShadowBinding BindShadows(rg::PassContext& context, const xgSharedPtr<ViewShadows>& shadows)
        {
            ShadowBinding binding;
            if (!shadows)
                return binding;
            binding.Shadows = shadows.get();
            binding.Sun = shadows->Sun.Map ? context.BindlessIndex(shadows->Sun.Map) : 0;
            binding.Atlas = shadows->Atlas ? context.BindlessIndex(shadows->Atlas) : 0;
            if (shadows->Occlusion)
                binding.Occlusion = context.BindlessIndex(shadows->Occlusion);
            return binding;
        }

        // Whether soft shadows read blocks of the shadow maps, and can.
        bool UsesShadowBlocks(const RenderResources& resources)
        {
            return resources.SoftShadows >= 3 && static_cast<bool>(resources.ShadowBlocksPipeline);
        }

        // The blocks of a shadow map, made again for the parts of it that were drawn (in texels), or for all of it when they weren't kept.
        MapBlocks AddShadowBlocks(rg::RenderGraph& graph, RenderResources& resources, const char* name, const char* group, rg::TextureRef map, uint32_t width,
            uint32_t height, rg::ShadowBlocks& blocks, std::vector<rg::SunRect> parts)
        {
            MapBlocks added;
            bool created = false;
            if (!blocks.Acquire(*resources.Device, width, height, created))
                return added;
            added.Index = resources.Device->BufferIndex(blocks.Buffer);
            if (added.Index == rhi::InvalidBindless)
                return added;
            added.Buffer = graph.ImportBuffer(name, blocks.Buffer, blocks.Bytes, created ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::ShaderRead);
            if (!blocks.Ready)
                parts.assign(1, { 0, 0, static_cast<int32_t>(width), static_cast<int32_t>(height) });
            blocks.Ready = true;
            if (parts.empty())
                return added;
            blocks.Planned = true;
            rg::PassBuilder pass = graph.AddPass(name, rg::PassType::Compute);
            pass.SetGroup(group);
            pass.Read(map);
            added.Buffer = pass.Write(added.Buffer, rg::BufferAccess::StorageWrite);
            pass.SetExecute([pipeline = resources.ShadowBlocksPipeline, map, buffer = added.Buffer, index = added.Index, width, height, held = &blocks, parts = std::move(parts)](rg::PassContext& context) {
                rhi::CommandList& commands = context.Commands();
                commands.BindPipeline(pipeline);
                shaders::ShadowBlocksConstants constants = {};
                constants.Map = context.BindlessIndex(map);
                constants.Blocks = index;
                for (uint32_t level = 0; level < rg::ShadowBlockLevels; ++level)
                {
                    const uint32_t shift = rg::ShadowBlockShift(level);
                    if (level > 0)
                        commands.BufferBarrier(context.Buffer(buffer), rhi::BufferState::Storage, rhi::BufferState::Storage);
                    constants.FromDepth = level == 0 ? 1u : 0u;
                    constants.Source = constants.Target;
                    constants.Target = static_cast<uint32_t>(rg::ShadowBlockOffset(width, height, level));
                    constants.Row = width >> shift;
                    for (const rg::SunRect& part : parts)
                    {
                        const uint32_t round = (1u << shift) - 1;
                        constants.Origin[0] = static_cast<uint32_t>(part.X0) >> shift;
                        constants.Origin[1] = static_cast<uint32_t>(part.Y0) >> shift;
                        constants.Size[0] = ((static_cast<uint32_t>(part.X1) + round) >> shift) - constants.Origin[0];
                        constants.Size[1] = ((static_cast<uint32_t>(part.Y1) + round) >> shift) - constants.Origin[1];
                        commands.PushConstants(&constants, sizeof(constants));
                        commands.Dispatch((constants.Size[0] + 7) / 8, (constants.Size[1] + 7) / 8, 1);
                    }
                }
                held->Recorded = true;
            });
            return added;
        }

        // A view pass that draws on top of the view's colour and depth (loaded), advancing both versions. Surface passes
        // (lit) also read the view's shadow maps, its ambient occlusion and the render textures its materials sample that were rendered earlier in
        // this graph; record gets the shadows to bind.
        template <typename Record>
        void AddViewPass(rg::ViewSetup& setup, const char* name, Record&& record, bool lit = false, const CulledList& culled = {},
            const CulledList& late = {})
        {
            ViewData& view = *setup.View.Find<ViewData>();
            ViewResources& targets = *setup.View.Find<ViewResources>();
            rg::PassBuilder pass = setup.Graph.AddPass(name);
            pass.SetGroup(view.Group);
            ReadCulled(pass, culled);
            ReadCulled(pass, late);
            const xgSharedPtr<ViewShadows> shadows = lit ? ReadShadows(setup, pass, true) : nullptr;
            if (const FrameData* frame = lit ? setup.Frame.Find<FrameData>() : nullptr)
                for (uint64_t target : view.View->ReadTargets)
                    for (const auto& entry : frame->ViewColors)
                        if (entry.first == target)
                            pass.Read(entry.second);
            targets.Color = pass.WriteColor(targets.Color, rhi::LoadOp::Load);
            targets.Depth = pass.WriteDepth(targets.Depth, rhi::LoadOp::Load);
            if constexpr (std::is_invocable_v<Record, rg::PassContext&, const ShadowBinding&>)
                pass.SetExecute([record = std::forward<Record>(record), shadows](rg::PassContext& context) mutable { record(context, BindShadows(context, shadows)); });
            else
                pass.SetExecute(std::forward<Record>(record));
        }

        float Dot3(const float* a, const float* b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        void Cross3(const float* a, const float* b, float* out)
        {
            out[0] = a[1] * b[2] - a[2] * b[1];
            out[1] = a[2] * b[0] - a[0] * b[2];
            out[2] = a[0] * b[1] - a[1] * b[0];
        }

        bool Normalize3(float* v)
        {
            const float length = std::sqrt(Dot3(v, v));
            if (length < 1e-6f)
                return false;
            for (int c = 0; c < 3; ++c)
                v[c] /= length;
            return true;
        }

        // Where the camera of a view looks and what it sees up to the shadow distance.
        struct SunCamera
        {
            float Eye[3];
            float Forward[3];
            float Right[3];
            float Up[3];
            float TangentX;
            float TangentY;
            float Distance;
        };

        bool SunCameraOf(const RenderViewState& view, const SceneEnvironment& environment, SunCamera& out)
        {
            const RenderViewCamera& camera = view.Camera;
            const float eye[3] = { camera.Eye.x, camera.Eye.y, camera.Eye.z };
            const float target[3] = { camera.Target.x, camera.Target.y, camera.Target.z };
            const float up[3] = { camera.Up.x, camera.Up.y, camera.Up.z };
            for (int c = 0; c < 3; ++c)
            {
                out.Eye[c] = eye[c];
                out.Forward[c] = target[c] - eye[c];
            }
            if (!Normalize3(out.Forward))
                return false;
            Cross3(up, out.Forward, out.Right);
            if (!Normalize3(out.Right))
                return false;
            Cross3(out.Forward, out.Right, out.Up);
            const float aspect = view.Height > 0 ? static_cast<float>(view.Width) / static_cast<float>(view.Height) : 1.0f;
            out.TangentY = std::tan((camera.FovY > 0.0f ? camera.FovY : 1.0471976f) * 0.5f);
            out.TangentX = out.TangentY * aspect;
            const float nearZ = camera.NearZ > 0.0f ? camera.NearZ : 0.1f;
            const float cameraFar = camera.FarZ > nearZ ? camera.FarZ : 100.0f;
            const float corner = view.OrthographicSize > 0.0f ? 1.0f : std::sqrt(1.0f + out.TangentX * out.TangentX + out.TangentY * out.TangentY);
            out.Distance = (std::min)(cameraFar * corner, environment.ShadowDistance > 0.0f ? environment.ShadowDistance : DefaultShadowDistance);
            return true;
        }

        // The sphere of the one cascade of an orthographic view: around all it sees up to the shadow distance, a little larger so that the
        // fade at its end stays outside.
        void OrthographicSphere(const RenderViewState& view, const SunCamera& camera, float center[3], float& radius)
        {
            const float halfHeight = view.OrthographicSize;
            const float halfWidth = halfHeight * camera.TangentX / camera.TangentY;
            const float half = camera.Distance * 0.5f;
            radius = std::ceil(std::sqrt(halfHeight * halfHeight + halfWidth * halfWidth + half * half) / 0.9f * 16.0f) / 16.0f;
            for (int c = 0; c < 3; ++c)
                center[c] = camera.Eye[c] + camera.Forward[c] * half;
        }

        // Plans the view's sun shadow, once per frame: moves its cascades with the camera and collects the parts to draw. Not Valid when
        // the view's world has no sun shadow.
        SunPlan& PlanSun(rg::ViewSetup& setup, RenderResources& resources, const RenderViewState& state)
        {
            if (SunPlan* planned = setup.View.Find<SunPlan>())
                return *planned;
            SunPlan& plan = setup.View.Add<SunPlan>();
            if (!resources.ShadowPipeline || !resources.SunShadows || !ViewLit(resources, state))
                return plan;
            const RenderWorld& world = resources.WorldOf(state);
            if (!world.HasEnvironment || world.Draws.empty())
                return plan;
            const SceneEnvironment& environment = world.Environment;
            ViewShadow& shadow = plan.Shadow;
            shadow.Light = PassLightIndex(world, environment.ShadowLight);
            if (shadow.Light == NoShadowLight || world.Lights[static_cast<size_t>(environment.ShadowLight)].Type != LightType::Directional)
                return plan;
            SunCamera camera;
            if (!SunCameraOf(state, environment, camera) || !rg::BuildSunAxes(world.Lights[static_cast<size_t>(environment.ShadowLight)].Direction, shadow.Axes))
                return plan;

            const bool orthographic = state.OrthographicSize > 0.0f;
            const uint32_t edge = std::bit_floor(std::clamp(environment.ShadowResolution ? environment.ShadowResolution : DefaultShadowResolution, 256u, 4096u));
            shadow.Count = orthographic ? 1u : environment.ShadowCascades ? (std::min)(environment.ShadowCascades, rg::MaxSunCascades) : rg::DefaultSunCascades;
            shadow.Size = shadow.Count == 1 ? edge : edge / 2;
            bool created = false;
            rg::SunView* held = resources.SunShadows->Acquire(state.Id, edge, shadow.Count == 2 ? edge / 2 : edge, created);
            if (!held)
            {
                if (created)
                    xg::Log(xg::MessageType::Warning, "[Render] the sun casts no shadow in a view: its %u wide shadow map can't be created", edge);
                return plan;
            }
            plan.Valid = true;
            plan.Created = created;
            plan.Held = held;
            const bool skipHidden = HasFlag(state.Flags, RenderViewFlags::HideEditorHidden);
            const bool recorded = held->Recorded.exchange(false);
            const bool turned = held->Cascades[0].Valid && !(held->Axes == shadow.Axes);
            if ((held->Planned && !recorded) || turned || held->World != state.World || held->SkipHidden != skipHidden || held->Count != shadow.Count || held->Size != shadow.Size)
                held->Forget();
            held->World = state.World;
            held->SkipHidden = skipHidden;
            held->Count = shadow.Count;
            held->Size = shadow.Size;
            held->Axes = shadow.Axes;

            const bool soft = resources.SoftShadows != 0 && world.Lights[static_cast<size_t>(environment.ShadowLight)].Position[3] > 0.0f;
            plan.Blocks = soft && UsesShadowBlocks(resources);
            float ends[rg::MaxSunCascades];
            rg::SunCascadeEnds(shadow.Count, camera.Distance, environment.ShadowCascades ? environment.ShadowCascadeSplits : nullptr, ends);
            std::copy_n(camera.Eye, 3, shadow.Center);
            uint64_t texels = 0;
            uint32_t drawn = 0;
            for (uint32_t i = 0; i < shadow.Count; ++i)
            {
                float center[3];
                float radius;
                if (orthographic)
                {
                    OrthographicSphere(state, camera, center, radius);
                    std::copy_n(center, 3, shadow.Center);
                    ends[i] = radius;
                }
                else
                    rg::SunSphere(camera.Eye, camera.Forward, camera.TangentX, camera.TangentY, ends[i], turned, center, radius);
                rg::SunCascade& cascade = held->Cascades[i];
                std::vector<rg::SunRect> parts;
                rg::MoveSunCascade(cascade, shadow.Axes, center, radius, shadow.Size, !resources.SunShadows->Keep, parts, soft ? rg::SoftSunBorder : rg::SunBorder,
                    soft ? rg::SoftSunReach : 0.0f);
                rg::SunMatrix(cascade, shadow.Axes, shadow.Size, plan.Matrices[i]);
                shadow.Cascades[i][0] = cascade.Texel;
                shadow.Cascades[i][1] = ends[i];
                shadow.Cascades[i][2] = cascade.DepthStart;
                shadow.Cascades[i][3] = 1.0f / cascade.DepthRange;
                std::vector<rg::SunPiece> pieces;
                for (const rg::SunRect& part : parts)
                    rg::CutSunPart(cascade, shadow.Size, part, static_cast<int32_t>((i & 1) * shadow.Size), static_cast<int32_t>((i >> 1) * shadow.Size), pieces);
                for (const rg::SunPiece& piece : pieces)
                {
                    SunPart& part = plan.Parts.emplace_back();
                    part.Cascade = i;
                    part.Piece = piece;
                    rg::SunCullMatrix(cascade, shadow.Axes, piece.Part, part.CullMatrix);
                    texels += static_cast<uint64_t>(piece.Part.Area());
                }
                drawn += pieces.empty() ? 0u : 1u;
            }
            held->Planned = !plan.Parts.empty();
            plan.All = texels == static_cast<uint64_t>(shadow.Size) * shadow.Size * shadow.Count;
            resources.SunShadowCascades += shadow.Count;
            resources.SunShadowCascadesDrawn += drawn;
            resources.SunShadowTexelsDrawn += texels;
            return plan;
        }

        bool ShowsSceneDraws(RenderResources& resources, const RenderViewState& state)
        {
            if (state.World == 0 && HasFlag(state.Flags, RenderViewFlags::HideSceneDraws))
                return false;
            return !resources.WorldOf(state).Draws.empty();
        }

        // One list to cull on the GPU: Occlusion replaces the plain frustum test.
        struct CullJob
        {
            CulledList* List = nullptr;
            shaders::CullConstants Constants = {};
            bool Occlusion = false;
            shaders::OcclusionConstants Test = {};
        };

        // The constants and buffers of a list's culling: false when the CPU has to cull it.
        bool PlanCull(RenderResources& resources, rg::RenderGraph& graph, uint64_t key, const char* name, const std::vector<SceneDraw>& draws,
            const rg::GpuScene& instances, const float* viewProjection, uint32_t skipFlags, CulledList& list, shaders::CullConstants& constants)
        {
            if (!instances.Binned() || instances.Instances() != draws.size())
                return false;
            constants = {};
            constants.SlotCount = instances.Live();
            constants.BinCount = static_cast<uint32_t>(instances.Bins().size());
            if (rg::CullGroupsOf(constants).Compact > rg::MaxDispatchGroups)
                return false;
            rg::CullBufferStore::Buffers buffers;
            if (!resources.CullBuffers->Acquire(key, rg::CullWorkBytes(constants.SlotCount), rg::CullArgumentBytes(constants.BinCount), buffers))
                return false;
            rg::BuildCullPlanes(viewProjection, constants.Planes);
            constants.Instances = instances.BufferIndex();
            constants.Slots = instances.SlotBufferIndex();
            constants.Bins = instances.BinBufferIndex();
            constants.Work = resources.Device->BufferIndex(buffers.Work);
            constants.Arguments = resources.Device->BufferIndex(buffers.Arguments);
            constants.SkipFlags = skipFlags;
            char label[48];
            std::snprintf(label, sizeof(label), "%s Instances", name);
            list.Work = graph.ImportBuffer(label, buffers.Work, buffers.WorkBytes,
                buffers.Created ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::ShaderRead);
            std::snprintf(label, sizeof(label), "%s Arguments", name);
            list.Arguments = graph.ImportBuffer(label, buffers.Arguments, buffers.ArgumentBytes,
                buffers.Created ? rhi::BufferState::Undefined : rhi::BufferState::Indirect, rhi::BufferState::Indirect);
            list.Key = key;
            if (constants.Work != rhi::InvalidBindless && constants.Arguments != rhi::InvalidBindless)
                return true;
            list = {};
            return false;
        }

        // The three compute passes that cull jobs, and the readback of their counts. occlusion is the plan their occlusion
        // tests use (null without any): the early ones read its history, the late one reads its pyramid and writes the history.
        void AddCullPasses(rg::RenderGraph& graph, RenderResources& resources, const char* group, const char* const names[4], const std::vector<CullJob>& jobs,
            ViewOcclusion* occlusion)
        {
            for (uint32_t step = 0; step < 3; ++step)
            {
                rg::PassBuilder pass = graph.AddPass(names[step], rg::PassType::Compute);
                pass.SetGroup(group);
                for (const CullJob& job : jobs)
                {
                    job.List->Work = pass.Write(job.List->Work, rg::BufferAccess::StorageWrite);
                    if (step == 2)
                        job.List->Arguments = pass.Write(job.List->Arguments, rg::BufferAccess::StorageWrite);
                    if (step != 0 || !job.Occlusion || !occlusion)
                        continue;
                    if (job.Test.Late == 0)
                    {
                        pass.Read(occlusion->History, rg::BufferAccess::ShaderRead);
                        continue;
                    }
                    pass.Read(occlusion->Pyramid, rg::BufferAccess::ShaderRead);
                    occlusion->History = pass.Write(occlusion->History, rg::BufferAccess::StorageWrite);
                }
                const rhi::PipelineHandle occlusionPipeline = resources.OcclusionPipeline;
                pass.SetExecute([pipeline = resources.CullPipelines[step], occlusionPipeline, step, jobs](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    rhi::PipelineHandle bound;
                    for (const CullJob& job : jobs)
                    {
                        const bool occludes = step == 0 && job.Occlusion;
                        const rhi::PipelineHandle needed = occludes ? occlusionPipeline : pipeline;
                        if (bound != needed)
                        {
                            commands.BindPipeline(needed);
                            bound = needed;
                        }
                        if (occludes)
                            commands.SetConstants(&job.Test, sizeof(job.Test));
                        const rg::CullGroups groups = rg::CullGroupsOf(job.Constants);
                        commands.PushConstants(&job.Constants, sizeof(job.Constants));
                        commands.Dispatch(step == 0 ? groups.Test : step == 1 ? groups.Count : groups.Compact, 1, 1);
                    }
                });
            }
            if (!resources.Readbacks)
                return;
            for (const CullJob& job : jobs)
                resources.Readbacks->RequestBuffer(graph, job.List->Key, job.List->Arguments, 0,
                    static_cast<uint32_t>(rg::CullArgumentBytes(job.Constants.BinCount)), names[3]);
        }

        // The buffers and constants of drawing the view's scene by meshlet: false when none of it is. Bins get meshlets only
        // where occlusion culling runs, since that is what makes them worth it.
        bool PlanMeshlets(RenderResources& resources, rg::RenderGraph& graph, const RenderViewState& state, const rg::GpuScene& instances,
            const ViewOcclusion& occlusion, const shaders::CullConstants& early, ViewMeshlets& meshlets, rg::BufferRef& arguments)
        {
            const uint32_t bins = static_cast<uint32_t>(instances.MeshletBins().size());
            if (bins == 0)
                return false;
            constexpr uint64_t TriangleBytes = 3 * sizeof(uint32_t);
            constexpr uint64_t FirstBytes = 32ull << 20;
            const uint64_t all = (std::min)(instances.MeshletTriangles() * TriangleBytes, resources.MeshletMaxIndexBytes);
            uint64_t indexBytes = (std::min)(all, FirstBytes);
            const rg::ReadbackStore::Result* results = resources.Readbacks ? resources.Readbacks->Latest(MeshletKey(state.Id, false)) : nullptr;
            if (results && results->Data.size() >= sizeof(rg::MeshletCounts))
            {
                rg::MeshletCounts counts;
                std::memcpy(&counts, results->Data.data(), sizeof(counts));
                indexBytes = (std::min)(all, (std::max)(indexBytes, static_cast<uint64_t>(counts.InView) * TriangleBytes * 5 / 4));
            }
            rg::CullBufferStore::MeshletBuffers buffers;
            if (!resources.CullBuffers->AcquireMeshlets(MeshletKey(state.Id, false), instances.MeshletBlocks(), bins, indexBytes, buffers))
                return false;
            rhi::Device& device = *resources.Device;
            meshlets.Cull = early;
            meshlets.Cull.Bins = instances.MeshletBufferIndex();
            meshlets.Cull.Work = device.BufferIndex(buffers.Work.Buffer);
            meshlets.Cull.Arguments = device.BufferIndex(buffers.Arguments[0].Buffer);
            meshlets.Cull.SlotCount = instances.MeshletBlocks();
            meshlets.Cull.BinCount = bins;
            meshlets.LateArgumentsIndex = device.BufferIndex(buffers.Arguments[1].Buffer);
            meshlets.Test = occlusion.Test;
            meshlets.Test.History = device.BufferIndex(buffers.History.Buffer);
            meshlets.Test.TakeAll = buffers.History.Created ? 1u : 0u;
            meshlets.Test.MeshletIndices = device.BufferIndex(buffers.Indices.Buffer);
            meshlets.Test.InstanceArguments = early.Arguments;
            meshlets.Test.MeshletCapacity = static_cast<uint32_t>((std::min)(buffers.Indices.Bytes / TriangleBytes, static_cast<uint64_t>(UINT32_MAX / 3)));
            meshlets.Test.MeshletMinTriangles = static_cast<uint32_t>((std::min)(resources.MeshletMinTriangles, static_cast<uint64_t>(UINT32_MAX)));
            for (const uint32_t index : { meshlets.Cull.Work, meshlets.Cull.Arguments, meshlets.LateArgumentsIndex, meshlets.Test.History, meshlets.Test.MeshletIndices })
                if (index == rhi::InvalidBindless)
                    return false;
            auto import = [&graph](const char* name, const rg::CullBufferStore::MeshletBuffer& buffer, rhi::BufferState state) {
                return graph.ImportBuffer(name, buffer.Buffer, buffer.Bytes, buffer.Created ? rhi::BufferState::Undefined : state, state);
            };
            meshlets.Work = import("Meshlet Work", buffers.Work, rhi::BufferState::ShaderRead);
            meshlets.History = import("Meshlets Visible Last Frame", buffers.History, rhi::BufferState::ShaderRead);
            meshlets.Indices = import("Meshlet Indices", buffers.Indices, rhi::BufferState::Index);
            meshlets.LateArguments = import("Meshlet Late Arguments", buffers.Arguments[1], rhi::BufferState::Indirect);
            arguments = import("Meshlet Arguments", buffers.Arguments[0], rhi::BufferState::Indirect);
            return true;
        }

        // The four compute passes of the early or (with the depth pyramid) late meshlet steps, and the readback of their counts.
        void AddMeshletPasses(rg::ViewSetup& setup, RenderResources& resources, const ViewData& view, ViewMeshlets& meshlets, rg::BufferRef& arguments,
            rg::BufferRef instanceArguments, rg::BufferRef pyramid)
        {
            const bool late = meshlets.Test.Late != 0;
            constexpr const char* Names[2][5] = {
                { "View.Meshlets.Test", "View.Meshlets.Count", "View.Meshlets.Plan", "View.Meshlets.Indices", "View.Meshlets.Counts" },
                { "View.Meshlets.Late.Test", "View.Meshlets.Late.Count", "View.Meshlets.Late.Plan", "View.Meshlets.Late.Indices", "View.Meshlets.Late.Counts" },
            };
            const uint32_t blocks = meshlets.Cull.SlotCount;
            const uint32_t groups[4] = { blocks, (blocks + 63) / 64, 1, blocks };
            for (uint32_t step = 0; step < 4; ++step)
            {
                rg::PassBuilder pass = setup.Graph.AddPass(Names[late ? 1 : 0][step], rg::PassType::Compute);
                pass.SetGroup(view.Group);
                meshlets.Work = pass.Write(meshlets.Work, rg::BufferAccess::StorageWrite);
                if (step == 0 && late)
                {
                    pass.Read(pyramid, rg::BufferAccess::ShaderRead);
                    meshlets.History = pass.Write(meshlets.History, rg::BufferAccess::StorageWrite);
                }
                else if (step == 0)
                    pass.Read(meshlets.History, rg::BufferAccess::ShaderRead);
                else if (step == 2)
                {
                    pass.Read(instanceArguments, rg::BufferAccess::ShaderRead);
                    arguments = pass.Write(arguments, rg::BufferAccess::StorageWrite);
                }
                else if (step == 3)
                    meshlets.Indices = pass.Write(meshlets.Indices, rg::BufferAccess::StorageWrite);
                pass.SetExecute([pipeline = resources.MeshletPipelines[step], cull = meshlets.Cull, test = meshlets.Test, count = groups[step]](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    commands.BindPipeline(pipeline);
                    commands.SetConstants(&test, sizeof(test));
                    commands.PushConstants(&cull, sizeof(cull));
                    commands.Dispatch(count, 1, 1);
                });
            }
            if (!resources.Readbacks)
                return;
            const uint64_t key = MeshletKey(view.View->Id, late);
            resources.Readbacks->RequestBuffer(setup.Graph, key, arguments, rg::MeshletCountsOffset(meshlets.Cull.BinCount),
                static_cast<uint32_t>(sizeof(rg::MeshletCounts)), Names[late ? 1 : 0][4]);
            const rg::ReadbackStore::Result* results = resources.Readbacks->Latest(key);
            if (!results || results->Data.size() < sizeof(rg::MeshletCounts))
                return;
            rg::MeshletCounts counts;
            std::memcpy(&counts, results->Data.data(), sizeof(counts));
            view.View->MeshletTrianglesDrawn += counts.Drawn;
            if (!late)
                view.View->MeshletTriangles = counts.Taken;
        }

        // View.Cull: culls the view's long draw lists on the GPU (scene/GpuCulling.h) in three compute passes, each doing
        // all of the view's lists, and asks for the resulting counts. Passes that draw those lists find them in ViewCulls. With
        // occlusion culling (ViewOcclusion) the scene list only gets what was visible last frame; AddOcclusion does the rest.
        class CullFeature final : public rg::RenderFeature
        {
        public:
            explicit CullFeature(RenderResources& resources) : RenderFeature("View.Cull", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                if (_resources.CullThreshold == UINT32_MAX || !_resources.CullBuffers)
                    return;
                const ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState& state = *view.View;
                const RenderWorld& world = _resources.WorldOf(state);
                const uint32_t skip = HasFlag(state.Flags, RenderViewFlags::HideEditorHidden) ? static_cast<uint32_t>(SceneDrawFlags::EditorHidden) : 0u;
                ViewCulls culls;
                ViewOcclusion occlusion;
                std::vector<CullJob> jobs;
                bool occludes = false;
                CullJob job;
                if (ShowsSceneDraws(_resources, state)
                    && Plan(setup, state, CullKey(state.Id, CullListKind::Scene), "Cull Scene", world.Draws, world.Instances, view.ViewProjection, skip, culls.Scene, job))
                {
                    occludes = PlanOcclusion(setup, view, world, job, occlusion);
                    jobs.push_back(job);
                }
                job = {};
                if (Plan(setup, state, CullKey(state.Id, CullListKind::Materials), "Cull Materials", state.MaterialDraws, state.Instances, view.ViewProjection, 0, culls.Materials, job))
                    jobs.push_back(job);
                std::vector<SunPart>& parts = PlanSun(setup, _resources, state).Parts;
                uint32_t number = 0;
                for (size_t i = 0; i < parts.size(); ++i)
                {
                    number = i > 0 && parts[i - 1].Cascade == parts[i].Cascade ? number + 1 : 0;
                    job = {};
                    if (Plan(setup, state, SunShadowKey(state.Id, parts[i].Cascade, number), "Cull Shadow", world.Draws, world.Instances, parts[i].CullMatrix, skip, parts[i].Culled, job))
                        jobs.push_back(job);
                }
                if (jobs.empty())
                    return;
                constexpr const char* Names[4] = { "View.Cull.Test", "View.Cull.Count", "View.Cull.Compact", "View.Cull.Counts" };
                AddCullPasses(setup.Graph, _resources, view.Group, Names, jobs, occludes ? &occlusion : nullptr);
                rg::BufferRef arguments;
                if (occludes && PlanMeshlets(_resources, setup.Graph, state, world.Instances, occlusion, jobs.front().Constants, occlusion.Meshlets, arguments))
                {
                    AddMeshletPasses(setup, _resources, view, occlusion.Meshlets, arguments, culls.Scene.Arguments, {});
                    culls.Scene.MeshletIndices = occlusion.Meshlets.Indices;
                    culls.Scene.MeshletArguments = arguments;
                }
                else
                    occlusion.Meshlets = {};
                setup.View.Add<ViewCulls>() = culls;
                if (occludes)
                    setup.View.Add<ViewOcclusion>() = occlusion;
            }

        private:
            bool Plan(rg::ViewSetup& setup, RenderViewState& state, uint64_t key, const char* name, const std::vector<SceneDraw>& draws,
                const rg::GpuScene& instances, const float* viewProjection, uint32_t skipFlags, CulledList& list, CullJob& job)
            {
                if (!PlanCull(_resources, setup.Graph, key, name, draws, instances, viewProjection, skipFlags, list, job.Constants))
                    return false;
                job.List = &list;
                ++state.GpuCulledLists;
                state.GpuTested += job.Constants.SlotCount;
                return true;
            }

            // Makes the scene's job the early half of occlusion culling: false when the view does without it. The overdraw
            // view shows everything that would be drawn, and writes no depth to test against.
            bool PlanOcclusion(rg::ViewSetup& setup, const ViewData& view, const RenderWorld& world, CullJob& job, ViewOcclusion& occlusion)
            {
                const RenderViewState& state = *view.View;
                if (!_resources.OcclusionPipeline || !_resources.PyramidPipeline || !_resources.LitPipeline || DebugDrawsWhole(state.DebugMode))
                    return false;
                const std::vector<rg::PyramidLevel> levels = rg::PyramidLevels(state.Width, state.Height);
                rg::CullBufferStore::OcclusionBuffers buffers;
                if (levels.empty() || !_resources.CullBuffers->AcquireOcclusion(CullKey(state.Id, CullListKind::Scene), rg::PyramidBytes(levels),
                        static_cast<uint64_t>(world.Instances.Instances()) * sizeof(uint32_t), buffers))
                    return false;
                shaders::OcclusionConstants& test = occlusion.Test;
                rg::SetPyramid(test, view.ViewProjection, state.Width, state.Height, levels);
                test.History = _resources.Device->BufferIndex(buffers.History);
                test.Pyramid = _resources.Device->BufferIndex(buffers.Pyramid);
                test.TakeAll = buffers.HistoryCreated ? 1u : 0u;
                occlusion.Pyramid = setup.Graph.ImportBuffer("Depth Pyramid", buffers.Pyramid, buffers.PyramidBytes,
                    buffers.PyramidCreated ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::ShaderRead);
                occlusion.History = setup.Graph.ImportBuffer("Visible Last Frame", buffers.History, buffers.HistoryBytes,
                    buffers.HistoryCreated ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::ShaderRead);
                if (test.History == rhi::InvalidBindless || test.Pyramid == rhi::InvalidBindless
                    || !PlanCull(_resources, setup.Graph, CullKey(state.Id, CullListKind::SceneLate), "Cull Scene Late", world.Draws, world.Instances, view.ViewProjection,
                        job.Constants.SkipFlags, occlusion.Late, occlusion.Cull))
                    return false;
                occlusion.Late.Late = true;
                job.Occlusion = true;
                job.Test = test;
                return true;
            }

            RenderResources& _resources;
        };

        // Occlusion culling, after the first pass that drew the view's early scene list: reduces the view's depth to the
        // pyramid, tests the scene again and publishes the late list (ViewCulls::SceneLate). True when that pass has to draw
        // the late list now; false when the view has no occlusion culling or an earlier pass did this.
        bool AddOcclusion(rg::ViewSetup& setup, RenderResources& resources)
        {
            ViewOcclusion* occlusion = setup.View.Find<ViewOcclusion>();
            if (!occlusion || occlusion->Done)
                return false;
            occlusion->Done = true;
            const ViewData& view = *setup.View.Find<ViewData>();
            const RenderViewState& state = *view.View;
            const rg::TextureRef depth = setup.View.Find<ViewResources>()->Depth;
            {
                rg::PassBuilder pass = setup.Graph.AddPass("View.Occlusion.Depth", rg::PassType::Compute);
                pass.SetGroup(view.Group);
                pass.Read(depth);
                occlusion->Pyramid = pass.Write(occlusion->Pyramid, rg::BufferAccess::StorageWrite);
                const rg::BufferRef pyramid = occlusion->Pyramid;
                const uint32_t index = occlusion->Test.Pyramid;
                pass.SetExecute([pipeline = resources.PyramidPipeline, depth, pyramid, index, width = state.Width, height = state.Height](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    commands.BindPipeline(pipeline);
                    shaders::PyramidConstants constants = {};
                    constants.Pyramid = index;
                    constants.Depth = context.BindlessIndex(depth);
                    constants.FromDepth = 1;
                    constants.SourceWidth = width;
                    constants.SourceHeight = height;
                    for (const rg::PyramidLevel& level : rg::PyramidLevels(width, height))
                    {
                        if (constants.FromDepth == 0)
                            commands.BufferBarrier(context.Buffer(pyramid), rhi::BufferState::Storage, rhi::BufferState::Storage);
                        constants.TargetOffset = level.Offset;
                        commands.PushConstants(&constants, sizeof(constants));
                        commands.Dispatch((level.Width + 7) / 8, (level.Height + 7) / 8, 1);
                        constants.FromDepth = 0;
                        constants.SourceOffset = level.Offset;
                        constants.SourceWidth = level.Width;
                        constants.SourceHeight = level.Height;
                    }
                });
            }
            CullJob job;
            job.List = &occlusion->Late;
            job.Constants = occlusion->Cull;
            job.Occlusion = true;
            job.Test = occlusion->Test;
            job.Test.Late = 1;
            constexpr const char* Names[4] = { "View.Occlusion.Test", "View.Occlusion.Count", "View.Occlusion.Compact", "View.Occlusion.Counts" };
            AddCullPasses(setup.Graph, resources, view.Group, Names, { job }, occlusion);
            ViewCulls& culls = *setup.View.Find<ViewCulls>();
            if (ViewMeshlets& meshlets = occlusion->Meshlets; meshlets)
            {
                meshlets.Cull.Arguments = meshlets.LateArgumentsIndex;
                meshlets.Test.InstanceArguments = occlusion->Cull.Arguments;
                meshlets.Test.Late = 1;
                AddMeshletPasses(setup, resources, view, meshlets, meshlets.LateArguments, occlusion->Late.Arguments, occlusion->Pyramid);
                occlusion->Late.MeshletIndices = culls.Scene.MeshletIndices = meshlets.Indices;
                occlusion->Late.MeshletArguments = meshlets.LateArguments;
            }
            culls.SceneLate = occlusion->Late;
            const rg::ReadbackStore::Result* results = resources.Readbacks ? resources.Readbacks->Latest(occlusion->Late.Key) : nullptr;
            if (results && results->Data.size() >= sizeof(uint32_t))
                std::memcpy(&view.View->Occluded, results->Data.data() + results->Data.size() - sizeof(uint32_t), sizeof(uint32_t));
            return true;
        }

        // Records the shadow casters of a world: every draw but those whose shader leaves out that pass.
        void RecordShadowCasters(RenderResources& resources, rhi::CommandList& commands, const RenderWorld& world, bool skipEditorHidden, const DrawCounts& counts,
            const float* viewProjection, const CulledDraws& culls, const float* cullMatrix = nullptr)
        {
            uint32_t drawn = 0;
            uint32_t culled = 0;
            rhi::PipelineHandle bound;
            RecordList(resources, commands, DrawList{ world.Draws, world.Instances, culls }, viewProjection, skipEditorHidden, counts, "Shadow Casters", [&](const SceneDraw& draw) {
                DrawClass sort;
                if (!resources.CasterPipeline(draw.Material))
                    return sort;
                const RenderShader* shader = ShaderOf(resources, draw);
                sort.Take = true;
                sort.Pipeline = shader && shader->Shadow ? resources.FindMaterial(draw.Material)->Shader : 0;
                return sort;
            },
                [&](const SceneDraw& a, const SceneDraw& b) { return resources.CasterPipeline(a.Material) == resources.CasterPipeline(b.Material); },
                [&](const SceneDraw& draw, uint32_t&, bool) {
                    const rhi::PipelineHandle pipeline = resources.CasterPipeline(draw.Material);
                    if (bound != pipeline)
                    {
                        commands.BindPipeline(pipeline);
                        bound = pipeline;
                    }
                    return true;
                }, drawn, culled, cullMatrix);
        }

        // LightShadows, before all views: the shadow maps of the point and spot lights that cast, all in one atlas, one set of tiles for the
        // views that show a world. A light's tile is as large as the light is in the view that shows it largest; lights no view
        // can see get none. A tile is only drawn again when its place, its light or a caster in its view changed. Passes the frame's changed
        // casters on to the sun's shadow maps too.
        class LightShadowFeature final : public rg::RenderFeature
        {
        public:
            explicit LightShadowFeature(RenderResources& resources) : RenderFeature("LightShadows", rg::FeatureScope::BeforeViews), _resources(resources) {}

            void SetupFrame(rg::FrameSetup& setup) override
            {
                const FrameData* frame = setup.Frame.Find<FrameData>();
                if (!frame || !frame->DrawsViews)
                    return;
                _resources.LightShadowDraws = {};
                _resources.LightShadowGpuLists = 0;
                _resources.LightShadowLights = 0;
                _resources.LightShadowTiles = 0;
                _resources.LightShadowTilesDrawn = 0;
                _resources.LightShadowTexels = 0;
                _resources.SunShadowCascades = 0;
                _resources.SunShadowCascadesDrawn = 0;
                _resources.SunShadowTexelsDrawn = 0;
                if (_resources.LightShadowAtlas && _resources.ShadowPipeline)
                    AddShadows(setup, *_resources.LightShadowAtlas);
                for (size_t i = 0; i < _resources.Worlds.size(); ++i)
                {
                    rg::GpuScene& instances = _resources.Worlds[i].Instances;
                    if (_resources.SunShadows)
                        _resources.SunShadows->NoteChanges(i, instances.AllCastersChanged(), instances.CasterChanges());
                    instances.ForgetCasterChanges();
                }
            }

        private:
            static constexpr const char* Group = "Light Shadows";

            // A light that casts in one of the frame's sets, and how large the views show it.
            struct Caster
            {
                size_t Set = 0;
                uint32_t Light = 0;
                uint32_t PassLight = 0;
                uint64_t Key = 0;
                float Pixels = 0.0f;
                // Its tiles (of cube ones, those in Faces) and its first place in the list of tiles.
                rg::ShadowProjectionKind Kind = rg::ShadowProjectionKind::Flat;
                uint32_t Faces = 0;
                size_t Place = 0;
            };

            struct Tile
            {
                uint64_t World = 0;
                bool SkipHidden = false;
                rg::ShadowTile Place;
                uint64_t Key = 0;
                float Matrix[16] = {};
                bool Drawn = true;
                CulledList Culled;
            };

            static uint32_t ViewsOf(const Caster& caster)
            {
                return caster.Kind == rg::ShadowProjectionKind::Flat ? 1 : caster.Kind == rg::ShadowProjectionKind::Curved ? rg::ShadowCurvedHalves : rg::ShadowCubeFaces;
            }

            static uint64_t TileKey(const Caster& caster, uint32_t face)
            {
                return caster.Key | static_cast<uint64_t>(face) << 3;
            }

            void AddShadows(rg::FrameSetup& setup, rg::ShadowAtlas& atlas)
            {
                std::map<uint64_t, rg::HeldTile> held = atlas.TakeHeld();
                FrameLightShadows shadows;
                std::vector<Caster> casters;
                for (const RenderViewState& view : _resources.Views)
                    if (view.Active && ViewLit(_resources, view))
                        AddCasters(view, shadows.Sets, casters);
                if (casters.empty())
                {
                    atlas.LastSizes.clear();
                    return;
                }
                bool created = false;
                const rhi::TextureHandle texture = atlas.Acquire(created);
                if (!texture && created)
                    xg::Log(xg::MessageType::Warning, "[Render] point and spot lights cast no shadows: their %u x %u shadow map can't be created", atlas.Size(), atlas.Size());
                if (!texture)
                    return;
                if (created)
                    held.clear();
                std::vector<rg::ShadowTile> places;
                std::map<uint64_t, uint32_t> sizes;
                for (size_t i = 0; i < casters.size(); ++i)
                {
                    const auto last = atlas.LastSizes.find(casters[i].Key);
                    rg::ShadowTile place;
                    place.Size = rg::ShadowTileSize(casters[i].Pixels, last != atlas.LastSizes.end() ? last->second : 0u);
                    place.Group = static_cast<uint32_t>(i) + 1;
                    sizes[casters[i].Key] = place.Size;
                    if (casters[i].Kind == rg::ShadowProjectionKind::Curved)
                        place.Size *= rg::CurvedShadowScale;
                    casters[i].Place = places.size();
                    for (uint32_t face = 0; face < ViewsOf(casters[i]); ++face)
                    {
                        if ((casters[i].Faces >> face & 1u) == 0)
                            continue;
                        const auto before = held.find(TileKey(casters[i], face));
                        rg::ShadowTile& added = places.emplace_back(place);
                        if (before == held.end())
                            continue;
                        added.X = before->second.Place.X;
                        added.Y = before->second.Place.Y;
                        added.HeldSize = before->second.Place.Size;
                    }
                }
                atlas.LastSizes = std::move(sizes);
                rg::PlaceShadowTiles(atlas.Size(), places);

                std::vector<Tile> tiles;
                std::vector<shaders::LightShadowTile> records;
                bool blocks = false;
                for (const Caster& caster : casters)
                {
                    LightShadowSet& set = shadows.Sets[caster.Set];
                    const SceneLight& light = _resources.Worlds[static_cast<size_t>(set.World)].Lights[caster.Light];
                    const size_t first = records.size();
                    const size_t firstTile = tiles.size();
                    const uint32_t views = ViewsOf(caster);
                    size_t place = caster.Place;
                    bool built = true;
                    for (uint32_t face = 0; face < views; ++face)
                    {
                        const bool drawn = (caster.Faces >> face & 1u) != 0;
                        Tile tile;
                        tile.World = set.World;
                        tile.SkipHidden = set.SkipHidden;
                        tile.Place = places[drawn ? place++ : caster.Place];
                        tile.Key = TileKey(caster, face);
                        shaders::LightShadowTile& record = records.emplace_back();
                        const bool soft = _resources.SoftShadows != 0 && light.Position[3] > 0.0f;
                        const uint32_t border = soft ? rg::SoftShadowReach(tile.Place.Size) + rg::SoftShadowMargin : rg::ShadowTileBorder;
                        built = built && (caster.Kind == rg::ShadowProjectionKind::Flat ? rg::BuildSpotShadow(light, tile.Place.Size, tile.Matrix, record.Place[3], border)
                            : caster.Kind == rg::ShadowProjectionKind::Curved ? rg::BuildCurvedShadow(light, face, tile.Place.Size, tile.Matrix, record.Place[3], border)
                            : rg::BuildCubeShadow(light, face, tile.Place.Size, tile.Matrix, record.Place[3], border));
                        if (!built || !drawn)
                            continue;
                        std::memcpy(record.Matrix, tile.Matrix, sizeof(record.Matrix));
                        record.Place[0] = static_cast<float>(tile.Place.X);
                        record.Place[1] = static_cast<float>(tile.Place.Y);
                        record.Place[2] = static_cast<float>(tile.Place.Size);
                        if (soft)
                            rg::SoftenLightShadow(light, caster.Kind, tile.Place.Size, record.Place[3], record.Soft);
                        blocks = blocks || (soft && caster.Kind != rg::ShadowProjectionKind::Curved);
                        const auto before = held.find(tile.Key);
                        tile.Drawn = !atlas.Keep || before == held.end() || before->second.Place.Size != tile.Place.Size || before->second.Place.X != tile.Place.X
                            || before->second.Place.Y != tile.Place.Y || std::memcmp(before->second.Matrix, tile.Matrix, sizeof(tile.Matrix)) != 0;
                        tiles.push_back(tile);
                    }
                    if (!built)
                    {
                        records.resize(first);
                        tiles.resize(firstTile);
                        continue;
                    }
                    FindChanges(light, std::span<Tile>(tiles).subspan(firstTile));
                    const int32_t number = static_cast<int32_t>(first) + 1;
                    set.Tiles[caster.PassLight] = caster.Kind == rg::ShadowProjectionKind::Flat ? number
                        : caster.Kind == rg::ShadowProjectionKind::Curved ? number + shaders::CurvedShadowTiles : -number;
                }
                rhi::TransientSlice slice;
                if (tiles.empty() || !_resources.Device->AllocateTransient(records.size() * sizeof(shaders::LightShadowTile), 16, slice))
                    return;
                shadows.Buffer = _resources.Device->BufferIndex(slice.Buffer);
                shadows.Offset = static_cast<uint32_t>(slice.Offset);
                if (shadows.Buffer == rhi::InvalidBindless)
                    return;
                std::memcpy(slice.Cpu, records.data(), records.size() * sizeof(shaders::LightShadowTile));

                std::set<std::pair<uint64_t, uint32_t>> lights;
                for (const Caster& caster : casters)
                    if (shadows.Sets[caster.Set].Tiles[caster.PassLight] != 0)
                        lights.emplace(shadows.Sets[caster.Set].World, caster.Light);
                _resources.LightShadowLights = static_cast<uint32_t>(lights.size());

                std::map<uint64_t, rg::HeldTile> holds;
                for (const Tile& tile : tiles)
                {
                    _resources.LightShadowTexels += static_cast<uint64_t>(tile.Place.Size) * tile.Place.Size;
                    rg::HeldTile& hold = holds[tile.Key];
                    hold.Place = tile.Place;
                    std::memcpy(hold.Matrix, tile.Matrix, sizeof(hold.Matrix));
                    hold.Fresh = tile.Drawn;
                }
                atlas.Hold(std::move(holds));
                _resources.LightShadowTiles = static_cast<uint32_t>(tiles.size());
                std::erase_if(tiles, [](const Tile& tile) { return !tile.Drawn; });
                _resources.LightShadowTilesDrawn = static_cast<uint32_t>(tiles.size());
                shadows.Atlas = setup.Graph.ImportTexture("Light Shadows", texture, atlas.Size(), atlas.Size(), RenderResources::DepthFormat,
                    created ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
                shadows.Size = atlas.Size();
                if (!tiles.empty())
                    AddAtlasPass(setup.Graph, atlas, shadows.Atlas, tiles);
                if (blocks && UsesShadowBlocks(_resources))
                {
                    std::vector<rg::SunRect> parts;
                    for (const Tile& tile : tiles)
                    {
                        const int32_t x = static_cast<int32_t>(tile.Place.X), y = static_cast<int32_t>(tile.Place.Y), size = static_cast<int32_t>(tile.Place.Size);
                        parts.push_back({ x, y, x + size, y + size });
                    }
                    shadows.Blocks = AddShadowBlocks(setup.Graph, _resources, "LightShadows.Blocks", Group, shadows.Atlas, atlas.Size(), atlas.Size(), atlas.Blocks, std::move(parts));
                }
                setup.Frame.Add<FrameLightShadows>() = std::move(shadows);
            }

            // Marks the tiles of a light in which a caster changed.
            void FindChanges(const SceneLight& light, std::span<Tile> tiles)
            {
                if (tiles.empty())
                    return;
                const rg::GpuScene& scene = _resources.Worlds[static_cast<size_t>(tiles[0].World)].Instances;
                if (scene.AllCastersChanged())
                    for (Tile& tile : tiles)
                        tile.Drawn = true;
                size_t unchanged = 0;
                float planes[rg::ShadowCubeFaces][6][4];
                for (size_t i = 0; i < tiles.size(); ++i)
                {
                    unchanged += tiles[i].Drawn ? 0 : 1;
                    rg::BuildCullPlanes(tiles[i].Matrix, planes[i]);
                }
                const float reach = light.Range * 1.1f;
                for (size_t c = 0; c < scene.CasterChanges().size() && unchanged > 0; ++c)
                {
                    const rg::CasterChange& change = scene.CasterChanges()[c];
                    bool reached = true;
                    for (int axis = 0; axis < 3; ++axis)
                        reached = reached && change.Min[axis] <= light.Position[axis] + reach && change.Max[axis] >= light.Position[axis] - reach;
                    if (tiles.size() > 1 && !reached && !change.Unbounded)
                        continue;
                    for (size_t i = 0; i < tiles.size(); ++i)
                    {
                        if (tiles[i].Drawn || !rg::TouchesShadow(planes[i], tiles[i].SkipHidden, change))
                            continue;
                        tiles[i].Drawn = true;
                        --unchanged;
                    }
                }
            }

            // Clears and draws tiles; what the others hold stays.
            void AddAtlasPass(rg::RenderGraph& graph, rg::ShadowAtlas& atlas, rg::TextureRef& texture, std::vector<Tile>& tiles)
            {
                const bool all = _resources.LightShadowTilesDrawn == _resources.LightShadowTiles;
                PlanCulling(graph, tiles);
                rg::PassBuilder pass = graph.AddPass("LightShadows.Atlas");
                pass.SetGroup(Group);
                for (const Tile& tile : tiles)
                    ReadCulled(pass, tile.Culled);
                texture = pass.WriteDepth(texture, all ? rhi::LoadOp::Clear : rhi::LoadOp::Load, 1.0f);
                pass.SetExecute([resources = &_resources, atlas = &atlas, tiles, all](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    for (const Tile& tile : tiles)
                    {
                        if (!all)
                            commands.ClearDepth(static_cast<int32_t>(tile.Place.X), static_cast<int32_t>(tile.Place.Y), tile.Place.Size, tile.Place.Size, 1.0f);
                        const RenderWorld* world = resources->FindWorld(tile.World);
                        if (!world)
                            continue;
                        commands.SetViewport(static_cast<float>(tile.Place.X), static_cast<float>(tile.Place.Y), static_cast<float>(tile.Place.Size),
                            static_cast<float>(tile.Place.Size));
                        commands.SetScissor(static_cast<int32_t>(tile.Place.X), static_cast<int32_t>(tile.Place.Y), tile.Place.Size, tile.Place.Size);
                        RecordShadowCasters(*resources, commands, *world, tile.SkipHidden, resources->LightShadowDraws, tile.Matrix, BindCulled(context, tile.Culled));
                    }
                    atlas->Recorded = true;
                });
            }

            static bool AnyHidden(const RenderWorld& world)
            {
                if (world.Instances.Binned())
                    return std::any_of(world.Instances.Bins().begin(), world.Instances.Bins().end(), [](const rg::InstanceBin& bin) { return bin.Hidden != 0; });
                return std::any_of(world.Draws.begin(), world.Draws.end(), EditorHidden);
            }

            // Adds the casting lights the view can see to its set, or their size in this view to what other views found.
            void AddCasters(const RenderViewState& view, std::vector<LightShadowSet>& sets, std::vector<Caster>& casters)
            {
                const RenderWorld& world = _resources.WorldOf(view);
                if (world.Draws.empty() || std::none_of(world.Lights.begin(), world.Lights.end(), rg::CastsLightShadow))
                    return;
                float viewProjection[16];
                ViewProjectionLH(view.Camera, static_cast<float>(view.Width) / static_cast<float>(view.Height), view.OrthographicSize, viewProjection);
                const bool skip = HasFlag(view.Flags, RenderViewFlags::HideEditorHidden);
                size_t set = 0;
                while (set < sets.size() && (sets[set].World != view.World || (!sets[set].EveryView && sets[set].SkipHidden != skip)))
                    ++set;
                if (set == sets.size())
                {
                    LightShadowSet& added = sets.emplace_back();
                    added.World = view.World;
                    added.EveryView = !AnyHidden(world);
                    added.SkipHidden = skip && !added.EveryView;
                }
                uint32_t passLight = 0;
                for (uint32_t i = 0; i < world.Lights.size() && passLight < shaders::MaxPassLights; ++i)
                {
                    const SceneLight& light = world.Lights[i];
                    if (light.Type == LightType::Ambient)
                        continue;
                    const uint32_t index = passLight++;
                    if (!rg::CastsLightShadow(light))
                        continue;
                    float center[3];
                    float radius;
                    rg::LightBounds(light, center, radius);
                    const float pixels = rg::PixelsOnScreen(view.Camera, view.OrthographicSize, viewProjection, view.Height, center, radius);
                    if (pixels <= 0.0f)
                        continue;
                    const auto same = std::find_if(casters.begin(), casters.end(), [&](const Caster& caster) { return caster.Set == set && caster.Light == i; });
                    if (same != casters.end())
                        same->Pixels = (std::max)(same->Pixels, pixels);
                    else
                    {
                        const rg::ShadowProjectionKind kind = rg::ShadowProjectionOf(light);
                        casters.push_back({ set, i, index, LightShadowKey(view.World, sets[set].SkipHidden, index), pixels, kind,
                            kind == rg::ShadowProjectionKind::Cube ? rg::ShadowFacesOf(light) : (1u << rg::ShadowCurvedHalves) - 1 });
                    }
                }
            }

            // Culls the tiles' casters on the GPU where their world's draw list is long enough.
            void PlanCulling(rg::RenderGraph& graph, std::vector<Tile>& tiles)
            {
                if (_resources.CullThreshold == UINT32_MAX || !_resources.CullBuffers)
                    return;
                std::vector<CullJob> jobs;
                for (Tile& tile : tiles)
                {
                    const RenderWorld& world = _resources.Worlds[static_cast<size_t>(tile.World)];
                    CullJob job;
                    if (!PlanCull(_resources, graph, tile.Key, "Cull Light Shadow", world.Draws, world.Instances, tile.Matrix,
                            tile.SkipHidden ? static_cast<uint32_t>(SceneDrawFlags::EditorHidden) : 0u, tile.Culled, job.Constants))
                        continue;
                    job.List = &tile.Culled;
                    jobs.push_back(job);
                }
                if (jobs.empty())
                    return;
                constexpr const char* Names[4] = { "LightShadows.Cull.Test", "LightShadows.Cull.Count", "LightShadows.Cull.Compact", "LightShadows.Cull.Counts" };
                AddCullPasses(graph, _resources, Group, Names, jobs, nullptr);
                _resources.LightShadowGpuLists = static_cast<uint32_t>(jobs.size());
            }

            RenderResources& _resources;
        };

        // View.Shadow: the sun's shadow for the view, up to four cascades in one depth texture that is kept between frames. Only what came into
        // range or changed is drawn (PlanSun), so there is no pass while nothing moves. Only views lit by a world whose
        // environment names a directional shadow light get one.
        class ShadowFeature final : public rg::RenderFeature
        {
        public:
            explicit ShadowFeature(RenderResources& resources) : RenderFeature("View.Shadow", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState& state = *view.View;
                const SunPlan& plan = PlanSun(setup, _resources, state);
                if (!plan.Valid)
                    return;
                ViewShadow& shadow = setup.View.Add<ViewShadow>();
                shadow = plan.Shadow;
                char name[48];
                std::snprintf(name, sizeof(name), "View %llu Sun Shadow", static_cast<unsigned long long>(state.Id));
                shadow.Map = setup.Graph.ImportTexture(name, plan.Held->Texture, plan.Held->Width, plan.Held->Height, RenderResources::DepthFormat,
                    plan.Created ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
                if (!plan.Parts.empty())
                    AddPass(setup, plan, shadow.Map);
                if (!plan.Blocks)
                    return;
                std::vector<rg::SunRect> parts;
                for (const SunPart& part : plan.Parts)
                    parts.push_back({ part.Piece.X, part.Piece.Y, part.Piece.X + part.Piece.Part.X1 - part.Piece.Part.X0, part.Piece.Y + part.Piece.Part.Y1 - part.Piece.Part.Y0 });
                shadow.Blocks = AddShadowBlocks(setup.Graph, _resources, "View.Shadow.Blocks", view.Group, shadow.Map, plan.Held->Width, plan.Held->Height, plan.Held->Blocks, std::move(parts));
            }

        private:
            void AddPass(rg::ViewSetup& setup, const SunPlan& plan, rg::TextureRef& map)
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState& state = *view.View;
                rg::PassBuilder pass = setup.Graph.AddPass("View.Shadow");
                pass.SetGroup(view.Group);
                for (const SunPart& part : plan.Parts)
                    ReadCulled(pass, part.Culled);
                map = pass.WriteDepth(map, plan.All ? rhi::LoadOp::Clear : rhi::LoadOp::Load, 1.0f);
                pass.SetExecute([resources = &_resources, target = &state, data = xgMakeShared<SunPlan>(plan)](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    for (const SunPart& part : data->Parts)
                    {
                        const rg::SunPiece& piece = part.Piece;
                        const uint32_t width = static_cast<uint32_t>(piece.Part.X1 - piece.Part.X0);
                        const uint32_t height = static_cast<uint32_t>(piece.Part.Y1 - piece.Part.Y0);
                        if (!data->All)
                            commands.ClearDepth(piece.X, piece.Y, width, height, 1.0f);
                        commands.SetViewport(static_cast<float>(piece.ViewportX), static_cast<float>(piece.ViewportY), static_cast<float>(data->Shadow.Size),
                            static_cast<float>(data->Shadow.Size));
                        commands.SetScissor(piece.X, piece.Y, width, height);
                        RecordShadowCasters(*resources, commands, resources->WorldOf(*target), HasFlag(target->Flags, RenderViewFlags::HideEditorHidden), *target,
                            data->Matrices[part.Cascade], BindCulled(context, part.Culled), part.CullMatrix);
                    }
                    data->Held->Recorded = true;
                });
            }

            RenderResources& _resources;
        };

        class ViewClearFeature final : public rg::RenderFeature
        {
        public:
            explicit ViewClearFeature(RenderResources& resources) : RenderFeature("View.Clear", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState& state = *view.View;
                ViewResources& targets = setup.View.Add<ViewResources>();
                char name[48];
                std::snprintf(name, sizeof(name), "View %llu Color", static_cast<unsigned long long>(state.Id));
                const RenderTextureSlot& slot = _resources.Textures[static_cast<size_t>(state.Id - 1)];
                targets.Output = setup.Graph.ImportTexture(name, slot.Texture, state.Width, state.Height, RenderResources::ViewColorFormat,
                    rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
                rg::PassBuilder pass = setup.Graph.AddPass("View.Clear");
                pass.SetGroup(view.Group);
                rg::TextureInfo color;
                color.Name = "View HDR Color";
                color.Size = rg::SizeMode::Absolute;
                color.Width = state.Width;
                color.Height = state.Height;
                color.Format = RenderResources::SceneColorFormat;
                targets.Color = pass.CreateTexture(color);
                rg::TextureInfo depth;
                depth.Name = "View Depth";
                depth.Size = rg::SizeMode::Absolute;
                depth.Width = state.Width;
                depth.Height = state.Height;
                depth.Format = RenderResources::DepthFormat;
                targets.Depth = pass.CreateTexture(depth);
                const bool keep = HasFlag(state.Flags, RenderViewFlags::NoClear) || state.CameraNoClear;
                const Color& background = state.Camera.ClearColor;
                const float* sky = state.Environment.Values.SkyColor;
                const Color shown = state.CameraSky ? Color(sky[0], sky[1], sky[2], sky[3]) : background;
                const float clear[4] = { ToLinear(shown.r), ToLinear(shown.g), ToLinear(shown.b), shown.a };
                const float none[4] = {};
                const float black[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
                const float* clearColor = DebugSkipsFeatures(state.DebugMode) ? black : keep ? none : clear;
                targets.Color = pass.WriteColor(targets.Color, rhi::LoadOp::Clear, clearColor);
                targets.Depth = pass.WriteDepth(targets.Depth, rhi::LoadOp::Clear, 1.0f);
            }

        private:
            RenderResources& _resources;
        };

        // ShaderParams of pass.output.hlsl after the inputs: exposure, curve, whether input 1 is the exposure entry and
        // the debug output (0 none, 1 as is, 2 as stored, 3 overdraw, 4 false colour), then the grade.
        struct OutputConstants
        {
            uint32_t Inputs[4];
            float Exposure;
            float Curve;
            float HasExposureEntry;
            float Mode;
            GradingConstants Grading;
        };

        // ShaderParams of pass.luminance.hlsl: the output transform's exposure parameters, then the source size.
        struct LuminanceConstants
        {
            uint32_t Inputs[4];
            float Exposure;
            float Curve;
            float HasExposureEntry;
            float Padding;
            float Width;
            float Height;
            float Padding2[2];
        };

        float OutputMode(RenderViewDebugMode mode)
        {
            switch (mode)
            {
            case RenderViewDebugMode::Meshlets:
            case RenderViewDebugMode::Wireframe:
            case RenderViewDebugMode::TextureDensity:
            case RenderViewDebugMode::Albedo: return 1.0f;
            case RenderViewDebugMode::Normals:
            case RenderViewDebugMode::Roughness:
            case RenderViewDebugMode::AmbientOcclusion: return 2.0f;
            case RenderViewDebugMode::Overdraw: return 3.0f;
            case RenderViewDebugMode::FalseColor: return 4.0f;
            default: return 0.0f;
            }
        }

        // The histogram's luminance samples of a view (RenderViewDebugFlags::Histogram): a quarter-size texture of the
        // HDR colour's luminance, read back for Renderer::GetRenderViewHistogram.
        void AddHistogramPasses(rg::ViewSetup& setup, RenderResources& resources, const ViewData& view, rg::TextureRef source, rg::TextureRef exposure,
            bool exposureLinear, const OutputConstants& output)
        {
            const RenderViewState& state = *view.View;
            if (!resources.LuminancePipeline || !resources.Readbacks || state.Width == 0 || state.Height == 0)
                return;
            rg::PassBuilder pass = setup.Graph.AddPass("View.Histogram");
            pass.SetGroup(view.Group);
            pass.Read(source);
            if (exposure)
                pass.Read(exposure);
            rg::TextureInfo info;
            info.Name = "Histogram Samples";
            info.Size = rg::SizeMode::Absolute;
            info.Width = (state.Width + 3) / 4;
            info.Height = (state.Height + 3) / 4;
            info.Format = RenderResources::SceneColorFormat;
            const rg::TextureRef samples = pass.WriteColor(pass.CreateTexture(info), rhi::LoadOp::DontCare);
            LuminanceConstants constants = {};
            constants.Exposure = output.Exposure;
            constants.Width = static_cast<float>(state.Width);
            constants.Height = static_cast<float>(state.Height);
            const rhi::PipelineHandle pipeline = resources.LuminancePipeline;
            pass.SetExecute([pipeline, constants, source, exposure, exposureLinear](rg::PassContext& context) {
                LuminanceConstants values = constants;
                values.Inputs[0] = context.BindlessIndex(source) | RenderResources::LinearInputBit;
                if (exposure)
                {
                    values.Inputs[1] = context.BindlessIndex(exposure) | (exposureLinear ? RenderResources::LinearInputBit : 0u);
                    values.HasExposureEntry = 1.0f;
                }
                rhi::CommandList& commands = context.Commands();
                commands.BindPipeline(pipeline);
                commands.PushConstants(&values, sizeof(values));
                commands.Draw(3);
            });
            resources.Readbacks->Request(setup.Graph, HistogramReadbackKey(state.Id), samples, RenderResources::SceneColorFormat, info.Width, info.Height,
                0, 0, info.Width, info.Height, "View.Histogram Readback");
        }

        // View.OutputTransform: the HDR colour times the exposure (the view environment's, and the xg.View.Exposure entry a
        // feature published), graded by xg.ColorGrading, through its tonemap curve, into the view's own sRGB texture, which is the
        // view colour from here on. A view that doesn't clear keeps what its texture held where nothing was drawn.
        class OutputTransformFeature final : public rg::RenderFeature
        {
        public:
            explicit OutputTransformFeature(RenderResources& resources) : RenderFeature("View.OutputTransform", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                ViewResources* targets = setup.View.Find<ViewResources>();
                if (!targets || !targets->Output || !targets->Color)
                    return;
                const RenderViewState& state = *view.View;
                const SceneEnvironment& environment = state.Environment.Values;
                OutputConstants constants = {};
                constants.Exposure = environment.Exposure;
                constants.Curve = static_cast<float>(static_cast<uint32_t>(environment.Tonemap));
                constants.Mode = OutputMode(state.DebugMode);
                if (const ViewColorGrading* grading = setup.View.Find<ViewColorGrading>())
                    constants.Grading = MakeGradingConstants(grading->Settings);
                const bool keep = HasFlag(state.Flags, RenderViewFlags::NoClear) || state.CameraNoClear;
                rg::TextureRef exposure;
                if (const ExternalSlots* slots = setup.View.Find<ExternalSlots>())
                    for (const auto& entry : slots->Entries)
                        if (entry.first == ExposureEntry && entry.second)
                            exposure = entry.second;
                rg::PassBuilder pass = setup.Graph.AddPass("View.OutputTransform");
                pass.SetGroup(view.Group);
                const rg::TextureRef source = targets->Color;
                pass.Read(source);
                if (exposure)
                    pass.Read(exposure);
                if (WantsAntiAliasing(_resources, state))
                {
                    rg::TextureInfo info;
                    info.Name = "View Jagged Color";
                    info.Size = rg::SizeMode::Absolute;
                    info.Width = state.Width;
                    info.Height = state.Height;
                    info.Format = RenderResources::ViewColorFormat;
                    info.TargetFormat = RenderResources::ViewTargetFormat;
                    targets->Color = pass.WriteColor(pass.CreateTexture(info), rhi::LoadOp::DontCare);
                }
                else
                {
                    targets->Output = pass.WriteColor(targets->Output, keep ? rhi::LoadOp::Load : rhi::LoadOp::DontCare);
                    targets->Color = targets->Output;
                }
                const rhi::PipelineHandle pipeline = keep ? _resources.OutputBlendPipeline : _resources.OutputPipeline;
                const auto& textures = setup.Graph.TextureResources();
                const bool exposureLinear = exposure && textures[exposure.Index].Info.Format == RenderResources::SceneColorFormat;
                if ((static_cast<uint32_t>(state.DebugFlags) & static_cast<uint32_t>(RenderViewDebugFlags::Histogram)) != 0)
                    AddHistogramPasses(setup, _resources, view, source, exposure, exposureLinear, constants);
                pass.SetExecute([pipeline, constants, source, exposure, exposureLinear](rg::PassContext& context) {
                    OutputConstants values = constants;
                    values.Inputs[0] = context.BindlessIndex(source) | RenderResources::LinearInputBit;
                    if (exposure)
                    {
                        values.Inputs[1] = context.BindlessIndex(exposure) | (exposureLinear ? RenderResources::LinearInputBit : 0u);
                        values.HasExposureEntry = 1.0f;
                    }
                    rhi::CommandList& commands = context.Commands();
                    commands.BindPipeline(pipeline);
                    commands.PushConstants(&values, sizeof(values));
                    commands.Draw(3);
                });
            }

        private:
            RenderResources& _resources;
        };

        // View.AntiAliasing: the view's picture smoothed into its own texture (AddAntiAliasing).
        class AntiAliasingFeature final : public rg::RenderFeature
        {
        public:
            explicit AntiAliasingFeature(RenderResources& resources) : RenderFeature("View.AntiAliasing", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override { AddAntiAliasing(setup, _resources); }

        private:
            RenderResources& _resources;
        };

        class ViewDrawsFeature final : public rg::RenderFeature
        {
        public:
            explicit ViewDrawsFeature(RenderResources& resources) : RenderFeature("View.Lit", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                if (view.View->Draws.empty() || !_resources.LitPipeline)
                    return;
                RenderResources* resources = &_resources;
                RenderViewState* state = view.View;
                const ViewData* data = &view;
                AddViewPass(setup, "View.Lit", [resources, state, data](rg::PassContext& context) {
                    rhi::CommandList& commands = context.Commands();
                    commands.BindPipeline(resources->LitPipeline);
                    for (const RenderViewDraw& draw : state->Draws)
                        if (const RenderMesh* mesh = resources->FindMesh(draw.Mesh))
                            RecordDirectMesh(commands, *mesh, draw.World, data->ViewProjection, resources->TextureIndex(draw.Texture));
                });
            }

        private:
            RenderResources& _resources;
        };

        // True when any of draws would be recorded in mode (a deferred view's forward passes are skipped when the
        // G-buffer took everything).
        bool AnyInMode(RenderResources& resources, const std::vector<SceneDraw>& draws, const rg::GpuScene& instances, DrawMode mode)
        {
            if (mode == DrawMode::Forward)
                return !draws.empty();
            if (instances.Binned())
            {
                for (const rg::InstanceBin& bin : instances.Bins())
                {
                    SceneDraw draw = {};
                    draw.Material = bin.Material;
                    if (bin.Count != 0 && resources.FindMesh(bin.Mesh) && InMode(resources, draw, mode))
                        return true;
                }
                return false;
            }
            for (const SceneDraw& draw : draws)
                if (resources.FindMesh(draw.Mesh) && InMode(resources, draw, mode))
                    return true;
            return false;
        }

        // The overdraw, meshlet, wireframe, texture density and lit edges debug views draw everything forward, so a deferred view's forward passes take the G-buffer draws.
        DrawMode ModeFor(const RenderViewState& state, DrawMode mode)
        {
            return mode == DrawMode::ForwardOnly && DebugDrawsForward(state.DebugMode) ? DrawMode::Forward : mode;
        }

        class MaterialDrawsFeature final : public rg::RenderFeature
        {
        public:
            MaterialDrawsFeature(RenderResources& resources, DrawMode mode)
                : RenderFeature("View.Materials", rg::FeatureScope::View), _resources(resources), _mode(mode) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                const DrawMode mode = ModeFor(*view.View, _mode);
                if (!AnyInMode(_resources, view.View->MaterialDraws, view.View->Instances, mode))
                    return;
                RenderResources* resources = &_resources;
                RenderViewState* state = view.View;
                const ViewData* data = &view;
                const CulledList culled = CullsOf(setup).Materials;
                AddViewPass(setup, "View.Materials", [resources, state, data, culled, mode](rg::PassContext& context, const ShadowBinding& shadow) {
                    RecordSceneDraws(*resources, context.Commands(), DrawList{ state->MaterialDraws, state->Instances, BindCulled(context, culled) },
                        data->ViewProjection, false, *state, shadow, mode);
                }, true, culled);
            }

        private:
            RenderResources& _resources;
            DrawMode _mode;
        };

        class SceneDrawsFeature final : public rg::RenderFeature
        {
        public:
            SceneDrawsFeature(RenderResources& resources, DrawMode mode)
                : RenderFeature("View.Scene", rg::FeatureScope::View), _resources(resources), _mode(mode) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState* state = view.View;
                const DrawMode mode = ModeFor(*state, _mode);
                const RenderWorld& shown = _resources.WorldOf(*state);
                if (!ShowsSceneDraws(_resources, *state) || !AnyInMode(_resources, shown.Draws, shown.Instances, mode))
                    return;
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                auto draw = [&](const char* name, const CulledList& culled, const CulledList& late) {
                    AddViewPass(setup, name, [resources, state, data, culled, late, mode](rg::PassContext& context, const ShadowBinding& shadow) {
                        const RenderWorld& world = resources->WorldOf(*state);
                        const bool skipEditorHidden = HasFlag(state->Flags, RenderViewFlags::HideEditorHidden);
                        RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, culled) }, data->ViewProjection,
                            skipEditorHidden, *state, shadow, mode);
                        if (late)
                            RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, late) },
                                data->ViewProjection, skipEditorHidden, *state, shadow, mode);
                    }, true, culled, late);
                };
                const ViewCulls culls = CullsOf(setup);
                draw("View.Scene", culls.Scene, culls.SceneLate);
                if (AddOcclusion(setup, _resources))
                    draw("View.Scene.Late", CullsOf(setup).SceneLate, {});
            }

        private:
            RenderResources& _resources;
            DrawMode _mode;
        };

        // View.Depth (xg.Forward): the depth of the scene and material draws that InDepthPass takes, before the view is lit, for
        // the features in the gap Before Lighting. Only there when one of them runs.
        class DepthFeature final : public rg::RenderFeature
        {
        public:
            DepthFeature(RenderResources& resources, const ExternalFeatures& external)
                : RenderFeature("View.Depth", rg::FeatureScope::View), _resources(resources), _external(external) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                if (!_resources.DepthPipeline || !_resources.LitPipeline || !setup.View.Find<ViewResources>() || !_external.Wants(XG_RenderGapBeforeLighting, setup))
                    return;
                const ViewData& view = *setup.View.Find<ViewData>();
                const RenderViewState& state = *view.View;
                const RenderWorld& shown = _resources.WorldOf(state);
                const bool scene = ShowsSceneDraws(_resources, state) && AnyInMode(_resources, shown.Draws, shown.Instances, DrawMode::Depth);
                const bool materials = AnyInMode(_resources, state.MaterialDraws, state.Instances, DrawMode::Depth);
                if (!scene && !materials)
                    return;
                setup.View.Add<ViewDepthDrawn>();
                const ViewCulls culls = CullsOf(setup);
                AddPass(setup, view, "View.Depth", materials ? &culls.Materials : nullptr, scene ? &culls.Scene : nullptr);
                if (scene && AddOcclusion(setup, _resources))
                {
                    const CulledList late = CullsOf(setup).SceneLate;
                    AddPass(setup, view, "View.Depth.Late", nullptr, &late);
                }
            }

        private:
            // The material and scene draws, each unless its culled list is null.
            void AddPass(rg::ViewSetup& setup, const ViewData& view, const char* name, const CulledList* materials, const CulledList* scene)
            {
                ViewResources& targets = *setup.View.Find<ViewResources>();
                rg::PassBuilder pass = setup.Graph.AddPass(name);
                pass.SetGroup(view.Group);
                for (const CulledList* list : { materials, scene })
                    if (list)
                        ReadCulled(pass, *list);
                targets.Depth = pass.WriteDepth(targets.Depth, rhi::LoadOp::Load);
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                const bool drawsMaterials = materials != nullptr;
                const bool drawsScene = scene != nullptr;
                const CulledList materialList = materials ? *materials : CulledList{};
                const CulledList sceneList = scene ? *scene : CulledList{};
                pass.SetExecute([resources, data, drawsMaterials, drawsScene, materialList, sceneList](rg::PassContext& context) {
                    const RenderViewState& state = *data->View;
                    if (drawsMaterials)
                        Record(*resources, context.Commands(), DrawList{ state.MaterialDraws, state.Instances, BindCulled(context, materialList) }, *data, false);
                    if (drawsScene)
                    {
                        const RenderWorld& world = resources->WorldOf(state);
                        Record(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, sceneList) }, *data,
                            HasFlag(state.Flags, RenderViewFlags::HideEditorHidden));
                    }
                });
            }

            static void Record(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const ViewData& view, bool skipEditorHidden)
            {
                uint32_t drawn = 0;
                uint32_t culled = 0;
                rhi::PipelineHandle bound;
                RecordList(resources, commands, list, view.ViewProjection, skipEditorHidden, *view.View, "Depth Draws", [&](const SceneDraw& draw) {
                    DrawClass sort;
                    sort.Take = InMode(resources, draw, DrawMode::Depth);
                    return sort;
                }, [](const SceneDraw&, const SceneDraw&) { return true; }, [&](const SceneDraw&, uint32_t&, bool meshlet) {
                    const rhi::PipelineHandle pipeline = meshlet ? resources.DepthMeshletPipeline : resources.DepthPipeline;
                    if (bound != pipeline)
                    {
                        commands.BindPipeline(pipeline);
                        bound = pipeline;
                    }
                    return true;
                }, drawn, culled);
            }

            RenderResources& _resources;
            const ExternalFeatures& _external;
        };

        bool Invert4x4(const float* m, float* out)
        {
            float inv[16];
            inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
            inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
            inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
            inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
            inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
            inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
            inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
            inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
            inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
            inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
            inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
            inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
            inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
            inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
            inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
            inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
            const float determinant = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
            if (std::fabs(determinant) < 1e-20f)
                return false;
            for (int i = 0; i < 16; ++i)
                out[i] = inv[i] / determinant;
            return true;
        }

        rg::TextureRef CreateViewTexture(rg::PassBuilder& pass, const RenderViewState& state, const char* name, rhi::Format format,
            rhi::Format target = rhi::Format::Unknown)
        {
            rg::TextureInfo info;
            info.Name = name;
            info.Size = rg::SizeMode::Absolute;
            info.Width = state.Width;
            info.Height = state.Height;
            info.Format = format;
            info.TargetFormat = target;
            return pass.CreateTexture(info);
        }

        // Draws into the view's G-buffer, which the first pass creates, and into color, or one made for it when there is none: the material
        // draws unless materials is null (their culled list), and the scene draws.
        void AddGBufferPass(rg::ViewSetup& setup, RenderResources& shared, const ViewData& view, rg::TextureRef& color, ViewGBuffer& gbuffer, const char* name, bool first, bool scene,
            const CulledList* materials, const CulledList& sceneList, const CulledList& lateList = {})
        {
            RenderViewState* state = view.View;
            rg::PassBuilder pass = setup.Graph.AddPass(name);
            pass.SetGroup(view.Group);
            if (scene)
                ReadCulled(pass, sceneList);
            if (scene && lateList)
                ReadCulled(pass, lateList);
            if (materials)
                ReadCulled(pass, *materials);
            if (const FrameData* frame = setup.Frame.Find<FrameData>())
                for (uint64_t target : state->ReadTargets)
                    for (const auto& entry : frame->ViewColors)
                        if (entry.first == target)
                            pass.Read(entry.second);
            if (first)
            {
                gbuffer.Albedo = CreateViewTexture(pass, *state, "G-Buffer Albedo", RenderResources::GBufferAlbedoFormat, RenderResources::GBufferAlbedoTarget);
                gbuffer.Normal = CreateViewTexture(pass, *state, "G-Buffer Normal", RenderResources::GBufferNormalFormat);
                gbuffer.Material = CreateViewTexture(pass, *state, "G-Buffer Material", RenderResources::GBufferMaterialFormat);
            }
            const float zero[4] = {};
            const rhi::LoadOp load = first ? rhi::LoadOp::Clear : rhi::LoadOp::Load;
            const bool ownColor = !color;
            if (ownColor)
                color = CreateViewTexture(pass, *state, "G-Buffer Color", RenderResources::SceneColorFormat);
            color = pass.WriteColor(color, ownColor ? rhi::LoadOp::Clear : rhi::LoadOp::Load, zero);
            gbuffer.Albedo = pass.WriteColor(gbuffer.Albedo, load, zero);
            gbuffer.Normal = pass.WriteColor(gbuffer.Normal, load, zero);
            gbuffer.Material = pass.WriteColor(gbuffer.Material, load, zero);
            ViewResources& targets = *setup.View.Find<ViewResources>();
            targets.Depth = pass.WriteDepth(targets.Depth, rhi::LoadOp::Load);
            RenderResources* resources = &shared;
            const ViewData* data = &view;
            const bool drawsMaterials = materials != nullptr;
            const CulledList materialList = materials ? *materials : CulledList{};
            pass.SetExecute([resources, state, data, scene, drawsMaterials, materialList, sceneList, lateList](rg::PassContext& context) {
                const ShadowBinding none;
                if (drawsMaterials)
                    RecordSceneDraws(*resources, context.Commands(), DrawList{ state->MaterialDraws, state->Instances, BindCulled(context, materialList) },
                        data->ViewProjection, false, *state, none, DrawMode::GBuffer);
                if (scene)
                {
                    const RenderWorld& world = resources->WorldOf(*state);
                    const bool skipEditorHidden = HasFlag(state->Flags, RenderViewFlags::HideEditorHidden);
                    RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, sceneList) }, data->ViewProjection,
                        skipEditorHidden, *state, none, DrawMode::GBuffer);
                    if (lateList)
                        RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, lateList) }, data->ViewProjection,
                            skipEditorHidden, *state, none, DrawMode::GBuffer);
                }
            });
        }

        // View.GBuffer (xg.Deferred): the opaque scene and material draws whose shaders have a G-buffer stage, into the
        // view colour (emissive) plus albedo, normal and material targets, testing and writing the view depth.
        class GBufferFeature final : public rg::RenderFeature
        {
        public:
            explicit GBufferFeature(RenderResources& resources) : RenderFeature("View.GBuffer", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState* state = view.View;
                ViewResources* targets = setup.View.Find<ViewResources>();
                const RenderWorld& shown = _resources.WorldOf(*state);
                const bool scene = ShowsSceneDraws(_resources, *state) && AnyInMode(_resources, shown.Draws, shown.Instances, DrawMode::GBuffer);
                const bool materials = AnyInMode(_resources, state->MaterialDraws, state->Instances, DrawMode::GBuffer);
                if (!targets || !_resources.DeferredLightingPipeline || (!scene && !materials) || DebugDrawsForward(state->DebugMode))
                    return;
                ViewGBuffer& gbuffer = setup.View.Add<ViewGBuffer>();
                const ViewCulls culls = CullsOf(setup);
                AddGBufferPass(setup, _resources, view, targets->Color, gbuffer, "View.GBuffer", true, scene, materials ? &culls.Materials : nullptr, culls.Scene);
                if (scene && AddOcclusion(setup, _resources))
                    AddGBufferPass(setup, _resources, view, targets->Color, gbuffer, "View.GBuffer.Late", false, true, nullptr, CullsOf(setup).SceneLate);
            }

        private:
            RenderResources& _resources;
        };

        // ShaderParams of pass.deferred.hlsl after the inputs: the inverse view-projection.
        struct DeferredConstants
        {
            uint32_t Inputs[4];
            float InverseViewProjection[16];
        };

        // View.DeferredLighting (xg.Deferred): lights the G-buffer with the view's lights, sun shadow and fog into a new
        // HDR colour, which is the view colour from here on; pixels nothing was drawn into keep the view colour.
        class DeferredLightingFeature final : public rg::RenderFeature
        {
        public:
            explicit DeferredLightingFeature(RenderResources& resources) : RenderFeature("View.DeferredLighting", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                ViewResources* targets = setup.View.Find<ViewResources>();
                const ViewGBuffer* gbuffer = setup.View.Find<ViewGBuffer>();
                if (!targets || !gbuffer)
                    return;
                DeferredConstants constants = {};
                if (!Invert4x4(view.ViewProjection, constants.InverseViewProjection))
                    return;
                RenderViewState* state = view.View;
                rg::PassBuilder pass = setup.Graph.AddPass("View.DeferredLighting");
                pass.SetGroup(view.Group);
                const bool roughness = state->DebugMode == RenderViewDebugMode::Roughness;
                const rg::TextureRef inputs[4] = { roughness ? gbuffer->Material : targets->Color, gbuffer->Albedo, gbuffer->Normal, targets->Depth };
                for (const rg::TextureRef& input : inputs)
                    pass.Read(input);
                const xgSharedPtr<ViewShadows> shadow = ReadShadows(setup, pass, true);
                targets->Color = pass.WriteColor(CreateViewTexture(pass, *state, "View Lit Color", RenderResources::SceneColorFormat), rhi::LoadOp::DontCare);
                RenderResources* resources = &_resources;
                const rg::TextureRef color = inputs[0], albedo = inputs[1], normal = inputs[2], depth = inputs[3];
                pass.SetExecute([resources, state, constants, shadow, color, albedo, normal, depth](rg::PassContext& context) {
                    DeferredConstants values = constants;
                    values.Inputs[0] = context.BindlessIndex(color) | RenderResources::LinearInputBit;
                    values.Inputs[1] = context.BindlessIndex(albedo);
                    values.Inputs[2] = context.BindlessIndex(normal) | RenderResources::LinearInputBit;
                    values.Inputs[3] = context.BindlessIndex(depth) | RenderResources::LinearInputBit;
                    rhi::CommandList& commands = context.Commands();
                    shaders::PassConstants passConstants;
                    BuildPassConstants(*resources, *state, BindShadows(context, shadow), passConstants);
                    commands.BindPipeline(resources->DeferredLightingPipeline);
                    commands.SetPassConstants(&passConstants, sizeof(passConstants));
                    commands.PushConstants(&values, sizeof(values));
                    commands.Draw(3);
                });
            }

        private:
            RenderResources& _resources;
        };

        // View.Surfaces (xg.Forward): the G-buffer of a view that was lit while it was drawn, for its bounce light. Only there with it.
        class SurfacesFeature final : public rg::RenderFeature
        {
        public:
            explicit SurfacesFeature(RenderResources& resources) : RenderFeature("View.Surfaces", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                const ViewData& view = *setup.View.Find<ViewData>();
                const RenderViewState& state = *view.View;
                if (!WantsBounceLight(setup) || !setup.View.Find<ViewResources>())
                    return;
                const RenderWorld& shown = _resources.WorldOf(state);
                const bool scene = ShowsSceneDraws(_resources, state) && AnyInMode(_resources, shown.Draws, shown.Instances, DrawMode::GBuffer);
                const bool materials = AnyInMode(_resources, state.MaterialDraws, state.Instances, DrawMode::GBuffer);
                if (!scene && !materials)
                    return;
                const ViewCulls culls = CullsOf(setup);
                rg::TextureRef color;
                AddGBufferPass(setup, _resources, view, color, setup.View.Add<ViewGBuffer>(), "View.Surfaces", true, scene, materials ? &culls.Materials : nullptr, culls.Scene,
                    culls.SceneLate);
            }

        private:
            RenderResources& _resources;
        };

        // View.BounceLight: the light surfaces send on to each other, added to the lit color (AddBounceLight).
        class BounceLightFeature final : public rg::RenderFeature
        {
        public:
            explicit BounceLightFeature(RenderResources& resources) : RenderFeature("View.BounceLight", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                const RenderViewState& state = *setup.View.Find<ViewData>()->View;
                AddBounceLight(setup, _resources, ViewLit(_resources, state)
                    && (static_cast<uint32_t>(state.Environment.Values.Flags) & static_cast<uint32_t>(SceneEnvironmentFlags::Fog)) != 0);
            }

        private:
            RenderResources& _resources;
        };

        // View.LitWireframe: the edges of the scene and material draws over the finished view (RenderViewDebugMode::LitWireframe).
        class LitWireframeFeature final : public rg::RenderFeature
        {
        public:
            explicit LitWireframeFeature(RenderResources& resources) : RenderFeature("View.LitWireframe", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState* state = view.View;
                if (state->DebugMode != RenderViewDebugMode::LitWireframe || !_resources.LitWireframePipeline)
                    return;
                const RenderWorld& shown = _resources.WorldOf(*state);
                const bool scene = ShowsSceneDraws(_resources, *state) && !shown.Draws.empty();
                const bool materials = !state->MaterialDraws.empty();
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                const ViewCulls culls = CullsOf(setup);
                if (scene)
                    AddViewPass(setup, "View.LitWireframe", [resources, state, data, culled = culls.Scene](rg::PassContext& context) {
                        const RenderWorld& world = resources->WorldOf(*state);
                        RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, culled) }, data->ViewProjection,
                            HasFlag(state->Flags, RenderViewFlags::HideEditorHidden), *state, {}, DrawMode::Forward, resources->LitWireframePipeline);
                    }, false, culls.Scene);
                if (materials)
                    AddViewPass(setup, "View.LitWireframe.Materials", [resources, state, data, culled = culls.Materials](rg::PassContext& context) {
                        RecordSceneDraws(*resources, context.Commands(), DrawList{ state->MaterialDraws, state->Instances, BindCulled(context, culled) },
                            data->ViewProjection, false, *state, {}, DrawMode::Forward, resources->LitWireframePipeline);
                    }, false, culls.Materials);
            }

        private:
            RenderResources& _resources;
        };

        // View.Density: the scene draws measured for Renderer::GetRenderViewDensity (RenderViewDebugFlags::Density) in a quarter-size
        // target with its own depth, read back. Culled apart from the view, so it is the same in every debug view mode.
        class DensityFeature final : public rg::RenderFeature
        {
        public:
            explicit DensityFeature(RenderResources& resources) : RenderFeature("View.Density", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                RenderViewState* state = view.View;
                if ((static_cast<uint32_t>(state->DebugFlags) & static_cast<uint32_t>(RenderViewDebugFlags::Density)) == 0 || !_resources.DensityMeasurePipeline
                    || !_resources.Readbacks || state->Width == 0 || state->Height == 0 || !ShowsSceneDraws(_resources, *state))
                    return;
                rg::PassBuilder pass = setup.Graph.AddPass("View.Density");
                pass.SetGroup(view.Group);
                rg::TextureInfo info;
                info.Name = "Density Samples";
                info.Size = rg::SizeMode::Absolute;
                info.Width = (state->Width + 3) / 4;
                info.Height = (state->Height + 3) / 4;
                info.Format = RenderResources::DensityFormat;
                const float none[4] = {};
                const rg::TextureRef samples = pass.WriteColor(pass.CreateTexture(info), rhi::LoadOp::Clear, none);
                rg::TextureInfo depth = info;
                depth.Name = "Density Depth";
                depth.Format = RenderResources::DepthFormat;
                pass.WriteDepth(pass.CreateTexture(depth), rhi::LoadOp::Clear, 1.0f);
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                pass.SetExecute([resources, state, data](rg::PassContext& context) {
                    const RenderWorld& world = resources->WorldOf(*state);
                    RecordSceneDraws(*resources, context.Commands(), DrawList{ world.Draws, world.Instances, {} }, data->SteadyViewProjection,
                        HasFlag(state->Flags, RenderViewFlags::HideEditorHidden), *state, {}, DrawMode::Forward, resources->DensityMeasurePipeline);
                });
                _resources.Readbacks->Request(setup.Graph, DensityReadbackKey(state->Id), samples, RenderResources::DensityFormat, info.Width, info.Height,
                    0, 0, info.Width, info.Height, "View.Density Readback");
            }

        private:
            RenderResources& _resources;
        };

        // What brings a line two pixels nearer in clip space, so a surface it lies on doesn't hide parts of it. The same for every
        // distance: in perspective a pixel grows with it as fast as depth gets coarser.
        float LineNearer(const float* m, uint32_t height)
        {
            const float up = std::sqrt(m[1] * m[1] + m[5] * m[5] + m[9] * m[9]);
            const float along = m[3] * m[3] + m[7] * m[7] + m[11] * m[11];
            if (!(up > 1e-12f) || height == 0)
                return 0.0f;
            const float pixels = 2.0f * 2.0f / (up * static_cast<float>(height));
            if (along < 0.5f)
                return pixels * std::sqrt(m[2] * m[2] + m[6] * m[6] + m[10] * m[10]);
            const float scale = (m[2] * m[3] + m[6] * m[7] + m[10] * m[11]) / along;
            const float share = (std::min)(pixels, 0.5f);
            return -(m[14] - scale * m[15]) * share / (1.0f - share);
        }

        // Draws count DebugLine of a buffer as strips.
        void RecordLines(RenderResources& resources, rg::PassContext& context, const float* viewProjection, rhi::PipelineHandle pipeline, rhi::BufferHandle buffer,
            uint64_t offset, uint32_t count)
        {
            shaders::LineConstants constants = {};
            std::memcpy(constants.ViewProjection, viewProjection, sizeof(constants.ViewProjection));
            constants.HalfSize[0] = 0.5f * static_cast<float>(context.Width());
            constants.HalfSize[1] = 0.5f * static_cast<float>(context.Height());
            constants.Nearer = LineNearer(viewProjection, context.Height());
            constants.Width = 1.0f;
            constants.Buffer = resources.Device->BufferIndex(buffer);
            constants.Offset = static_cast<uint32_t>(offset);
            if (constants.Buffer == rhi::InvalidBindless || count == 0)
                return;
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&constants, sizeof(constants));
            commands.Draw(count * 6);
        }

        class GridFeature final : public rg::RenderFeature
        {
        public:
            explicit GridFeature(RenderResources& resources) : RenderFeature("View.Grid", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                if (HasFlag(view.View->Flags, RenderViewFlags::HideTestScene) || HasFlag(view.View->Flags, RenderViewFlags::HideGrid)
                    || HasFlag(view.View->Flags, RenderViewFlags::PlayerView) || !_resources.LinePipeline)
                    return;
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                AddViewPass(setup, "View.Grid", [resources, data](rg::PassContext& context) {
                    RecordLines(*resources, context, data->SteadyViewProjection, resources->LinePipeline, resources->GridLines, 0, resources->GridLineCount);
                });
            }

        private:
            RenderResources& _resources;
        };

        bool DrawsLine(const DebugLine& line, bool overlay, bool sceneView)
        {
            const uint32_t flags = static_cast<uint32_t>(line.Flags);
            if (!sceneView && (flags & static_cast<uint32_t>(DebugLineFlags::SceneOnly)) != 0)
                return false;
            return ((flags & static_cast<uint32_t>(DebugLineFlags::NoDepthTest)) != 0) == overlay;
        }

        // Draws the frame's debug lines of one kind (depth-tested or overlay) from the frame's upload memory. Lines
        // flagged SceneOnly are skipped outside Scene views.
        void RecordDebugLines(RenderResources& resources, rg::PassContext& context, const float* viewProjection, bool overlay, bool sceneView)
        {
            uint32_t count = 0;
            for (const DebugLine& line : resources.DebugLines)
                if (DrawsLine(line, overlay, sceneView))
                    ++count;
            if (count == 0)
                return;
            rhi::TransientSlice slice;
            if (!resources.Device->AllocateTransient(static_cast<uint64_t>(count) * sizeof(DebugLine), 16, slice))
                return;
            auto* lines = reinterpret_cast<DebugLine*>(slice.Cpu);
            for (const DebugLine& line : resources.DebugLines)
            {
                if (DrawsLine(line, overlay, sceneView))
                    *lines++ = line;
            }
            Event event(context.Commands(), overlay ? "Overlay Lines (%u)" : "Debug Lines (%u)", count);
            RecordLines(resources, context, viewProjection, overlay ? resources.OverlayLinePipeline : resources.LinePipeline, slice.Buffer, slice.Offset, count);
        }

        class DebugLinesFeature final : public rg::RenderFeature
        {
        public:
            explicit DebugLinesFeature(RenderResources& resources) : RenderFeature("View.DebugLines", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                if (view.View->World != 0 || HasFlag(view.View->Flags, RenderViewFlags::HideSceneDraws) || _resources.DebugLines.empty() || !_resources.LinePipeline)
                    return;
                RenderResources* resources = &_resources;
                const ViewData* data = &view;
                const bool sceneView = view.Kind == rg::ViewKind::Scene;
                AddViewPass(setup, "View.DebugLines", [resources, data, sceneView](rg::PassContext& context) {
                    RecordDebugLines(*resources, context, data->SteadyViewProjection, false, sceneView);
                    RecordDebugLines(*resources, context, data->SteadyViewProjection, true, sceneView);
                });
            }

        private:
            RenderResources& _resources;
        };

        class GameUIPipeline
        {
        public:
            rhi::PipelineHandle Get(RenderResources& resources, rhi::Format color, bool depth, bool tested)
            {
                if (_pipeline || _failed)
                    return _pipeline;
                const bool dxil = resources.Device->GetCapabilities().Shaders == ShaderFormat::DXIL;
                rhi::GraphicsPipelineDesc desc;
                desc.VS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_gameUiVS, sizeof(shaders::dxil::_gameUiVS) }
                               : rhi::ShaderBytecode{ shaders::spirv::_gameUiVS, sizeof(shaders::spirv::_gameUiVS) };
                desc.PS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_gameUiPS, sizeof(shaders::dxil::_gameUiPS) }
                               : rhi::ShaderBytecode{ shaders::spirv::_gameUiPS, sizeof(shaders::spirv::_gameUiPS) };
                desc.ColorFormat = color;
                if (depth)
                    desc.DepthFormat = RenderResources::DepthFormat;
                desc.DepthTest = tested;
                desc.Blend = rhi::BlendMode::Alpha;
                desc.DebugName = depth ? "World UI" : "Game UI";
                _pipeline = resources.Device->CreateGraphicsPipeline(desc);
                _failed = !_pipeline;
                if (_pipeline)
                    resources.Variants.Add(rg::PipelineSource::BuiltIn);
                return _pipeline;
            }

        private:
            rhi::PipelineHandle _pipeline;
            bool _failed = false;
        };

        // The constants of game.ui.hlsl.
        struct GameUIConstants
        {
            float ToClip[16];
            uint32_t Buffer;
            uint32_t Primitives;
            uint32_t Transforms;
            uint32_t Clips;
            uint32_t Textures;
            uint32_t Backdrop;
            float Pixel[2];
        };

        void RecordGameUI(RenderResources& resources, rhi::CommandList& commands, const GameUIList& list, const float* toClip, rhi::PipelineHandle pipeline,
            uint32_t first, uint32_t count, uint32_t backdrop, float width, float height)
        {
            const uint64_t primitives = list.Primitives.size() * sizeof(UIPrimitive);
            const uint64_t transforms = list.Transforms.size() * sizeof(UITransform);
            const uint64_t clips = list.Clips.size() * sizeof(UIClip);
            const uint64_t textures = list.Textures.size() * sizeof(uint32_t);
            rhi::TransientSlice slice;
            if (!resources.Device->AllocateTransient(primitives + transforms + clips + textures, 16, slice))
                return;
            std::memcpy(slice.Cpu, list.Primitives.data(), static_cast<size_t>(primitives));
            std::memcpy(slice.Cpu + primitives, list.Transforms.data(), static_cast<size_t>(transforms));
            if (clips != 0)
                std::memcpy(slice.Cpu + primitives + transforms, list.Clips.data(), static_cast<size_t>(clips));
            uint8_t* slots = slice.Cpu + primitives + transforms + clips;
            for (uint64_t id : list.Textures)
            {
                const RenderTextureSlot* texture = resources.FindTexture(id);
                const uint32_t slot = resources.TextureIndex(id) | (texture && texture->Sampled ? RenderResources::LinearInputBit : 0u);
                std::memcpy(slots, &slot, sizeof(slot));
                slots += sizeof(slot);
            }
            GameUIConstants constants = {};
            std::memcpy(constants.ToClip, toClip, sizeof(constants.ToClip));
            constants.Buffer = resources.Device->BufferIndex(slice.Buffer);
            constants.Primitives = static_cast<uint32_t>(slice.Offset + first * sizeof(UIPrimitive));
            constants.Transforms = static_cast<uint32_t>(slice.Offset) + static_cast<uint32_t>(primitives);
            constants.Clips = constants.Transforms + static_cast<uint32_t>(transforms);
            constants.Textures = constants.Clips + static_cast<uint32_t>(clips);
            constants.Backdrop = backdrop;
            constants.Pixel[0] = 1.0f / width;
            constants.Pixel[1] = 1.0f / height;
            Event event(commands, "Game UI (%u)", count);
            commands.BindPipeline(pipeline);
            commands.PushConstants(&constants, sizeof(constants));
            commands.Draw(count * 6);
        }

        // The game's UI over the view, from records in the upload memory: one draw, whatever it shows.
        class GameUIFeature final : public rg::RenderFeature
        {
        public:
            explicit GameUIFeature(RenderResources& resources) : RenderFeature("View.UI", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                ViewResources& targets = *setup.View.Find<ViewResources>();
                if (view.View->UI.Primitives.empty())
                    return;
                const rhi::PipelineHandle pipeline = _pipeline.Get(_resources, RenderResources::ViewTargetFormat, false, false);
                if (!pipeline)
                    return;
                RenderResources* resources = &_resources;
                const GameUIList* list = &view.View->UI;
                const float width = static_cast<float>(view.View->Width);
                const float height = static_cast<float>(view.View->Height);
                for (const Part& part : Split(*list, width))
                {
                    rg::TextureRef behind;
                    if (part.Blur > 0.0f && _resources.DownsamplePipeline[0] && _resources.BlurPipeline[0])
                        behind = AddBlur(setup, view, targets.Color, part.Blur);
                    rg::PassBuilder pass = setup.Graph.AddPass("View.UI");
                    pass.SetGroup(view.Group);
                    if (const FrameData* frame = setup.Frame.Find<FrameData>())
                        for (uint64_t target : view.View->ReadTargets)
                            for (const auto& entry : frame->ViewColors)
                                if (entry.first == target)
                                    pass.Read(entry.second);
                    if (behind)
                        pass.Read(behind);
                    targets.Color = pass.WriteColor(targets.Color, rhi::LoadOp::Load);
                    pass.SetExecute([resources, list, pipeline, part, behind, width, height](rg::PassContext& context) {
                        RecordGameUI(*resources, context.Commands(), *list, list->ToClip, pipeline, part.First, part.Count,
                            behind ? context.BindlessIndex(behind) : UINoIndex, width, height);
                    });
                }
            }

        private:
            // Primitives drawn in one go. With a Blur, what is in the view before them is blurred by so many pixels first.
            struct Part
            {
                uint32_t First = 0;
                uint32_t Count = 0;
                float Blur = 0.0f;
            };

            static constexpr uint32_t MaxBlurs = 8;

            static std::vector<Part> Split(const GameUIList& list, float width)
            {
                std::vector<Part> parts(1);
                const auto pixels = [&](uint32_t transform) {
                    const float* m = list.Transforms[transform].M;
                    return std::sqrt(m[0] * m[0] + m[1] * m[1]) * std::abs(list.ToClip[0]) * width * 0.5f;
                };
                const auto bounds = [&](const UIPrimitive& primitive, float (&box)[4]) {
                    const float* m = list.Transforms[primitive.Transform].M;
                    const float grow = primitive.Kind == UIPrimitiveKind::Shadow ? primitive.Softness * 3.0f : 0.0f;
                    box[0] = box[1] = FLT_MAX;
                    box[2] = box[3] = -FLT_MAX;
                    for (int corner = 0; corner < 4; ++corner)
                    {
                        const float x = primitive.Rect[0] + ((corner & 1) != 0 ? primitive.Rect[2] + grow : -grow);
                        const float y = primitive.Rect[1] + ((corner & 2) != 0 ? primitive.Rect[3] + grow : -grow);
                        const float at[2] = { m[0] * x + m[2] * y + m[4], m[1] * x + m[3] * y + m[5] };
                        box[0] = (std::min)(box[0], at[0]);
                        box[1] = (std::min)(box[1], at[1]);
                        box[2] = (std::max)(box[2], at[0]);
                        box[3] = (std::max)(box[3], at[1]);
                    }
                };
                uint32_t blurs = 0;
                for (uint32_t i = 0; i < static_cast<uint32_t>(list.Primitives.size()); ++i)
                {
                    const UIPrimitive& primitive = list.Primitives[i];
                    Part& part = parts.back();
                    if (primitive.Kind == UIPrimitiveKind::Backdrop && blurs < MaxBlurs)
                    {
                        const float blur = (std::max)(primitive.Softness * pixels(primitive.Transform), 0.5f);
                        bool again = std::abs(blur - part.Blur) > 0.25f;
                        if (!again)
                        {
                            float mine[4];
                            bounds(primitive, mine);
                            for (uint32_t k = part.First; k < i && !again; ++k)
                            {
                                float other[4];
                                bounds(list.Primitives[k], other);
                                again = other[0] < mine[2] + blur && other[2] > mine[0] - blur && other[1] < mine[3] + blur && other[3] > mine[1] - blur;
                            }
                        }
                        if (again)
                        {
                            ++blurs;
                            if (part.Count == 0)
                                part.Blur = blur;
                            else
                                parts.push_back({ i, 0, blur });
                        }
                    }
                    ++parts.back().Count;
                }
                return parts;
            }

            rg::TextureRef AddFilter(rg::ViewSetup& setup, const ViewData& view, rg::TextureRef source, uint32_t width, uint32_t height,
                rhi::PipelineHandle pipeline, float x, float y, float radius)
            {
                rg::TextureInfo info;
                info.Name = "UI Background Blur";
                info.Size = rg::SizeMode::Absolute;
                info.Width = width;
                info.Height = height;
                info.Format = RenderResources::ViewColorFormat;
                info.TargetFormat = RenderResources::ViewTargetFormat;
                const rg::TextureRef target = setup.Graph.CreateTexture(info);
                rg::PassBuilder pass = setup.Graph.AddPass("View.UI Blur");
                pass.SetGroup(view.Group);
                pass.Read(source);
                const rg::TextureRef written = pass.WriteColor(target, rhi::LoadOp::DontCare);
                pass.SetExecute([pipeline, source, x, y, radius](rg::PassContext& context) {
                    struct FilterConstants
                    {
                        uint32_t Inputs[4];
                        float Params[4];
                    };
                    const FilterConstants constants = { { context.BindlessIndex(source), 0, 0, 0 }, { x, y, radius, 0.0f } };
                    context.Commands().BindPipeline(pipeline);
                    context.Commands().PushConstants(&constants, sizeof(constants));
                    context.Commands().Draw(3);
                });
                return written;
            }

            rg::TextureRef AddBlur(rg::ViewSetup& setup, const ViewData& view, rg::TextureRef color, float radius)
            {
                uint32_t width = view.View->Width;
                uint32_t height = view.View->Height;
                rg::TextureRef current = color;
                float reach = radius;
                for (int level = 0; level < 5 && (level == 0 || reach > 12.0f) && width > 8 && height > 8; ++level)
                {
                    const float x = 1.0f / static_cast<float>(width);
                    const float y = 1.0f / static_cast<float>(height);
                    width = (width + 1) / 2;
                    height = (height + 1) / 2;
                    current = AddFilter(setup, view, current, width, height, _resources.DownsamplePipeline[0], x, y, 0.0f);
                    reach *= 0.5f;
                }
                current = AddFilter(setup, view, current, width, height, _resources.BlurPipeline[0], 1.0f / static_cast<float>(width), 0.0f, reach);
                return AddFilter(setup, view, current, width, height, _resources.BlurPipeline[0], 0.0f, 1.0f / static_cast<float>(height), reach);
            }

            RenderResources& _resources;
            GameUIPipeline _pipeline;
        };

        // The game's UI on surfaces in the scene, far ones first: before the post effects, or on the finished picture.
        class SurfaceUIFeature final : public rg::RenderFeature
        {
        public:
            SurfaceUIFeature(RenderResources& resources, bool post)
                : RenderFeature(post ? "View.World UI Before Post" : "View.World UI", rg::FeatureScope::View), _resources(resources), _post(post) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                const RenderViewState& state = *view.View;
                if (_resources.UISurfaces.empty() || state.World != 0 || HasFlag(state.Flags, RenderViewFlags::HideSceneDraws) || DebugSkipsFeatures(state.DebugMode))
                    return;
                const float eye[3] = { state.Camera.Eye.x, state.Camera.Eye.y, state.Camera.Eye.z };
                const float forward[3] = { state.Camera.Target.x - eye[0], state.Camera.Target.y - eye[1], state.Camera.Target.z - eye[2] };
                xgSharedPtr<std::vector<Shown>> shown = xgMakeShared<std::vector<Shown>>();
                for (const UISurfaceInScene& surface : _resources.UISurfaces)
                    if (!surface.List.Primitives.empty() && Has(surface, UISurfaceFlags::AffectedByPost) == _post)
                        Add(*shown, surface, eye, forward, state.OrthographicSize > 0.0f, view.SteadyViewProjection);
                if (shown->empty())
                    return;
                std::stable_sort(shown->begin(), shown->end(), [](const Shown& a, const Shown& b) { return a.OnTop != b.OnTop ? b.OnTop : a.Away > b.Away; });
                const rhi::Format format = _post ? RenderResources::SceneColorFormat : RenderResources::ViewTargetFormat;
                const rhi::PipelineHandle tested = _pipeline.Get(_resources, format, true, true);
                const rhi::PipelineHandle over = _onTop.Get(_resources, format, true, false);
                if (!tested || !over)
                    return;
                RenderResources* resources = &_resources;
                const float width = static_cast<float>(state.Width);
                const float height = static_cast<float>(state.Height);
                AddViewPass(setup, _post ? "View.World UI Before Post" : "View.World UI", [resources, shown, tested, over, width, height](rg::PassContext& context, const ShadowBinding&) {
                    for (const Shown& entry : *shown)
                        RecordGameUI(*resources, context.Commands(), *entry.List, entry.ToClip, entry.OnTop ? over : tested, 0,
                            static_cast<uint32_t>(entry.List->Primitives.size()), UINoIndex, width, height);
                }, true);
            }

        private:
            struct Shown
            {
                const GameUIList* List;
                float ToClip[16];
                float Away;
                bool OnTop;
            };

            static bool Has(const UISurfaceInScene& surface, UISurfaceFlags flag)
            {
                return (static_cast<uint32_t>(surface.Place.Flags) & static_cast<uint32_t>(flag)) != 0;
            }

            static void Add(std::vector<Shown>& shown, const UISurfaceInScene& surface, const float* eye, const float* forward, bool flat, const float* viewProjection)
            {
                float world[16];
                std::memcpy(world, surface.Place.ToWorld, sizeof(world));
                if (Has(surface, UISurfaceFlags::FaceCamera))
                    FaceEye(surface.Place, eye, world);
                float to[3];
                for (int i = 0; i < 3; ++i)
                    to[i] = world[12 + i] + world[i] * surface.Place.Width * 0.5f + world[4 + i] * surface.Place.Height * 0.5f - eye[i];
                float behind[3];
                Cross3(world + 4, world, behind);
                if (!Has(surface, UISurfaceFlags::DoubleSided) && Dot3(behind, flat ? forward : to) <= 0.0f)
                    return;
                Shown& entry = shown.emplace_back();
                entry.List = &surface.List;
                entry.Away = Dot3(to, to);
                entry.OnTop = Has(surface, UISurfaceFlags::AlwaysOnTop);
                for (int row = 0; row < 4; ++row)
                    for (int column = 0; column < 4; ++column)
                    {
                        float sum = 0.0f;
                        for (int k = 0; k < 4; ++k)
                            sum += world[row * 4 + k] * viewProjection[k * 4 + column];
                        entry.ToClip[row * 4 + column] = sum;
                    }
            }

            RenderResources& _resources;
            GameUIPipeline _pipeline;
            GameUIPipeline _onTop;
            bool _post;
        };

        // A render texture that shows only UI: starts empty.
        class ScreenClearFeature final : public rg::RenderFeature
        {
        public:
            explicit ScreenClearFeature(RenderResources& resources) : RenderFeature("View.Clear", rg::FeatureScope::View), _resources(resources) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                ViewData& view = *setup.View.Find<ViewData>();
                const RenderViewState& state = *view.View;
                ViewResources& targets = setup.View.Add<ViewResources>();
                char name[48];
                std::snprintf(name, sizeof(name), "View %llu Color", static_cast<unsigned long long>(state.Id));
                const RenderTextureSlot& slot = _resources.Textures[static_cast<size_t>(state.Id - 1)];
                targets.Output = setup.Graph.ImportTexture(name, slot.Texture, state.Width, state.Height, RenderResources::ViewColorFormat,
                    rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
                rg::PassBuilder pass = setup.Graph.AddPass("View.Clear");
                pass.SetGroup(view.Group);
                const float none[4] = {};
                targets.Output = pass.WriteColor(targets.Output, rhi::LoadOp::Clear, none);
                targets.Color = targets.Output;
                pass.SetExecute([](rg::PassContext&) {});
            }

        private:
            RenderResources& _resources;
        };

        class UIFeature final : public rg::RenderFeature
        {
        public:
            explicit UIFeature(RenderResources& resources) : RenderFeature("UI", rg::FeatureScope::AfterViews), _resources(resources) {}

            void SetupFrame(rg::FrameSetup& setup) override
            {
                FrameData& frame = *setup.Frame.Find<FrameData>();
                UISurfaceState& surface = *frame.Surface;
                for (const UIDrawCommand& command : surface.Commands)
                {
                    RenderViewState* view = _resources.FindView(command.TextureId);
                    if (!view)
                        continue;
                    bool known = false;
                    for (const auto& entry : frame.ViewColors)
                        known = known || entry.first == view->Id;
                    if (known)
                        continue;
                    char name[48];
                    std::snprintf(name, sizeof(name), "View %llu Color", static_cast<unsigned long long>(view->Id));
                    const RenderTextureSlot& slot = _resources.Textures[static_cast<size_t>(view->Id - 1)];
                    frame.ViewColors.emplace_back(view->Id, setup.Graph.ImportTexture(name, slot.Texture, view->Width, view->Height,
                        RenderResources::ViewColorFormat, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead));
                }

                rg::PassBuilder pass = setup.Graph.AddPass("UI");
                char group[48];
                if (surface.Id == 0)
                    std::snprintf(group, sizeof(group), "Main Window");
                else
                    std::snprintf(group, sizeof(group), "Viewport Window %llu", static_cast<unsigned long long>(surface.Id));
                pass.SetGroup(group);
                for (const auto& entry : frame.ViewColors)
                {
                    bool shown = false;
                    for (const UIDrawCommand& command : surface.Commands)
                        shown = shown || command.TextureId == entry.first;
                    if (shown)
                        pass.Read(entry.second);
                }
                frame.Backbuffer = pass.WriteColor(frame.Backbuffer, rhi::LoadOp::Clear, _resources.ClearColor);
                const rhi::PipelineHandle pipeline = Pipeline(frame.SurfaceFormat);
                UIFeature* self = this;
                UISurfaceState* target = &surface;
                pass.SetExecute([self, target, pipeline](rg::PassContext& context) {
                    self->Record(context.Commands(), *target, pipeline, context.Width(), context.Height());
                });
            }

        private:
            rhi::PipelineHandle Pipeline(rhi::Format format)
            {
                for (const auto& entry : _pipelines)
                    if (entry.first == format)
                        return entry.second;
                static_assert(sizeof(UIVertex) == 20, "UIVertex layout must match the UI input layout");
                const rhi::VertexAttribute attributes[3] = {
                    { 0, rhi::Format::R32G32Float, static_cast<uint32_t>(offsetof(UIVertex, Position)), "POSITION" },
                    { 1, rhi::Format::R32G32Float, static_cast<uint32_t>(offsetof(UIVertex, UV)), "TEXCOORD0" },
                    { 2, rhi::Format::RGBA8Unorm,  static_cast<uint32_t>(offsetof(UIVertex, Color)), "COLOR0" },
                };
                const bool dxil = _resources.Device->GetCapabilities().Shaders == ShaderFormat::DXIL;
                rhi::GraphicsPipelineDesc desc;
                desc.VS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_uiTexturedVS, sizeof(shaders::dxil::_uiTexturedVS) }
                               : rhi::ShaderBytecode{ shaders::spirv::_uiTexturedVS, sizeof(shaders::spirv::_uiTexturedVS) };
                desc.PS = dxil ? rhi::ShaderBytecode{ shaders::dxil::_uiTexturedPS, sizeof(shaders::dxil::_uiTexturedPS) }
                               : rhi::ShaderBytecode{ shaders::spirv::_uiTexturedPS, sizeof(shaders::spirv::_uiTexturedPS) };
                desc.VertexStride = sizeof(UIVertex);
                desc.Attributes = attributes;
                desc.AttributeCount = 3;
                desc.ColorFormat = format;
                desc.Blend = rhi::BlendMode::Alpha;
                desc.DebugName = "UI";
                const rhi::PipelineHandle pipeline = _resources.Device->CreateGraphicsPipeline(desc);
                if (pipeline)
                {
                    _pipelines.emplace_back(format, pipeline);
                    _resources.Variants.Add(rg::PipelineSource::BuiltIn);
                }
                return pipeline;
            }

            void Record(rhi::CommandList& commands, UISurfaceState& surface, rhi::PipelineHandle pipeline, uint32_t width, uint32_t height)
            {
                if (surface.Commands.empty() || surface.Vertices.empty() || surface.Indices.empty())
                    return;
                if (surface.Display[2] <= 0.0f || surface.Display[3] <= 0.0f)
                    return;
                if (!pipeline)
                    return;
                rhi::Device& device = *_resources.Device;
                const uint64_t vertexBytes = surface.Vertices.size() * sizeof(UIVertex);
                const uint64_t indexBytes = surface.Indices.size() * sizeof(uint16_t);
                rhi::TransientSlice vertices;
                rhi::TransientSlice indices;
                if (!device.AllocateTransient(vertexBytes, 16, vertices) || !device.AllocateTransient(indexBytes, 16, indices))
                    return;
                std::memcpy(vertices.Cpu, surface.Vertices.data(), static_cast<size_t>(vertexBytes));
                std::memcpy(indices.Cpu, surface.Indices.data(), static_cast<size_t>(indexBytes));

                const float left = surface.Display[0];
                const float right = surface.Display[0] + surface.Display[2];
                const float top = surface.Display[1];
                const float bottom = surface.Display[1] + surface.Display[3];
                UIConstants constants = {};
                const float projection[16] =
                {
                    2.0f / (right - left),           0.0f,                            0.0f, 0.0f,
                    0.0f,                            2.0f / (top - bottom),           0.0f, 0.0f,
                    0.0f,                            0.0f,                            0.5f, 0.0f,
                    (right + left) / (left - right), (top + bottom) / (bottom - top), 0.5f, 1.0f,
                };
                std::memcpy(constants.Projection, projection, sizeof(projection));

                const float viewportWidth = (std::min)(surface.Display[2] * surface.Scale[0], static_cast<float>(width));
                const float viewportHeight = (std::min)(surface.Display[3] * surface.Scale[1], static_cast<float>(height));
                commands.SetViewport(0.0f, 0.0f, surface.Display[2] * surface.Scale[0], surface.Display[3] * surface.Scale[1]);
                commands.BindPipeline(pipeline);
                commands.BindVertexBuffer(vertices.Buffer, vertices.Offset);
                commands.BindIndexBuffer(indices.Buffer, indices.Offset, IndexFormat::UInt16);
                commands.PushConstants(&constants, sizeof(constants));

                uint32_t boundTexture = rhi::InvalidBindless;
                for (const UIDrawCommand& command : surface.Commands)
                {
                    if (command.IndexCount == 0 || !_resources.FindTexture(command.TextureId))
                        continue;
                    const float minX = (std::max)(0.0f, (command.Clip.min.x - surface.Display[0]) * surface.Scale[0]);
                    const float minY = (std::max)(0.0f, (command.Clip.min.y - surface.Display[1]) * surface.Scale[1]);
                    const float maxX = (std::min)(viewportWidth, (command.Clip.max.x - surface.Display[0]) * surface.Scale[0]);
                    const float maxY = (std::min)(viewportHeight, (command.Clip.max.y - surface.Display[1]) * surface.Scale[1]);
                    if (maxX <= minX || maxY <= minY)
                        continue;
                    const int32_t x0 = static_cast<int32_t>(minX);
                    const int32_t y0 = static_cast<int32_t>(minY);
                    const int32_t x1 = static_cast<int32_t>(maxX);
                    const int32_t y1 = static_cast<int32_t>(maxY);
                    if (x1 <= x0 || y1 <= y0)
                        continue;
                    commands.SetScissor(x0, y0, static_cast<uint32_t>(x1 - x0), static_cast<uint32_t>(y1 - y0));
                    const uint32_t texture = _resources.TextureIndex(command.TextureId);
                    if (texture != boundTexture)
                    {
                        commands.PushConstants(&texture, sizeof(texture), offsetof(UIConstants, Texture));
                        boundTexture = texture;
                    }
                    commands.DrawIndexed(command.IndexCount, command.IndexOffset, static_cast<int32_t>(command.VertexOffset));
                }
            }

            RenderResources& _resources;
            std::vector<std::pair<rhi::Format, rhi::PipelineHandle>> _pipelines;
        };
    }

    namespace
    {
        class VelocityFeature final : public rg::RenderFeature
        {
        public:
            VelocityFeature(RenderResources& resources, ExternalFeatures& external)
                : RenderFeature("View.Velocity", rg::FeatureScope::View), _resources(resources), _external(external) {}

            void SetupView(rg::ViewSetup& setup) override
            {
                if (setup.View.Find<ViewData>()->View->Temporal || _external.Reads(VelocityEntry, setup))
                    AddVelocity(setup, _resources);
            }

        private:
            RenderResources& _resources;
            ExternalFeatures& _external;
        };

        class TemporalAntiAliasingFeature final : public rg::RenderFeature
        {
        public:
            explicit TemporalAntiAliasingFeature(RenderResources& resources) : RenderFeature("View.TemporalAA", rg::FeatureScope::View), _resources(resources) {}
            void SetupView(rg::ViewSetup& setup) override { AddTemporalAntiAliasing(setup, _resources); }

        private:
            RenderResources& _resources;
        };

        void AddPostFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external)
        {
            pipeline.Add(xgMakeUnique<VelocityFeature>(resources, external));
            AddGapFeature(pipeline, resources, external, XG_RenderGapAfterOpaque);
            pipeline.Add(xgMakeUnique<TemporalAntiAliasingFeature>(resources));
            pipeline.Add(xgMakeUnique<SurfaceUIFeature>(resources, true));
            AddGapFeature(pipeline, resources, external, XG_RenderGapBeforePost);
            pipeline.Add(xgMakeUnique<OutputTransformFeature>(resources));
            pipeline.Add(xgMakeUnique<AntiAliasingFeature>(resources));
            AddGapFeature(pipeline, resources, external, XG_RenderGapAfterPost);
            pipeline.Add(xgMakeUnique<SurfaceUIFeature>(resources, false));
            pipeline.Add(xgMakeUnique<LitWireframeFeature>(resources));
            pipeline.Add(xgMakeUnique<DensityFeature>(resources));
            pipeline.Add(xgMakeUnique<GridFeature>(resources));
            pipeline.Add(xgMakeUnique<DebugLinesFeature>(resources));
            AddGapFeature(pipeline, resources, external, XG_RenderGapOverlay);
            pipeline.Add(xgMakeUnique<GameUIFeature>(resources));
            pipeline.Add(xgMakeUnique<UIFeature>(resources));
        }

        ShaderPassTags TagsOf(RenderResources& resources, const SceneDraw& draw)
        {
            const RenderShader* shader = ShaderOf(resources, draw);
            return shader ? shader->Tags : ShaderPassTags::Default;
        }

        // The draws of one list that carry any of tags, drawn with material in place of their own when it isn't 0.
        void RecordObjectDraws(RenderResources& resources, rhi::CommandList& commands, const DrawList& list, const float* viewProjection,
            bool skipEditorHidden, const RenderViewState& view, const ShadowBinding& shadow, ShaderPassTags tags, uint64_t material, PassSet& passSet,
            rhi::PipelineHandle& bound, bool selectedOnly = false)
        {
            uint32_t drawn = 0;
            uint32_t culled = 0;
            const RenderMaterial* replacement = material != 0 ? resources.FindMaterial(material) : nullptr;
            RecordList(resources, commands, list, viewProjection, skipEditorHidden, view, "Object Draws", [&](const SceneDraw& draw) {
                DrawClass sort;
                if ((static_cast<uint32_t>(TagsOf(resources, draw)) & static_cast<uint32_t>(tags)) == 0)
                    return sort;
                if (selectedOnly && (static_cast<uint32_t>(draw.Flags) & static_cast<uint32_t>(SceneDrawFlags::EditorSelected)) == 0)
                    return sort;
                sort.Take = true;
                if (!replacement)
                {
                    const RenderMaterial* own = resources.FindMaterial(draw.Material);
                    sort.Pipeline = own && resources.FindShader(own->Shader) ? own->Shader : 0;
                    sort.Material = draw.Material;
                }
                return sort;
            },
                [&](const SceneDraw& a, const SceneDraw& b) { return replacement || a.Material == b.Material; },
                [&](const SceneDraw& draw, uint32_t& texture, bool) {
                    return BeginMaterial(resources, commands, replacement ? replacement : resources.FindMaterial(draw.Material), view, shadow, false, false, passSet,
                        bound, texture);
                }, drawn, culled);
        }
    }

    void AddScreenFeatures(rg::RenderPipeline& pipeline, RenderResources& resources)
    {
        pipeline.Add(xgMakeUnique<ScreenClearFeature>(resources));
        pipeline.Add(xgMakeUnique<GameUIFeature>(resources));
    }

    void DeclareObjectDraws(rg::ViewSetup& setup, rg::PassBuilder& pass, RenderResources& resources, rg::TextureRef& color, rg::TextureRef& depth,
        uint32_t tags, uint64_t material, uint32_t flags)
    {
        ViewData& view = *setup.View.Find<ViewData>();
        const xgSharedPtr<ViewShadows> shadow = ReadShadows(setup, pass);
        if (const FrameData* frame = setup.Frame.Find<FrameData>())
            for (uint64_t target : view.View->ReadTargets)
                for (const auto& entry : frame->ViewColors)
                    if (entry.first == target)
                        pass.Read(entry.second);
        const bool clear = (flags & XG_RenderDrawObjectsClear) != 0;
        const bool selectedOnly = (flags & XG_RenderDrawObjectsSelected) != 0;
        ViewCulls culls = selectedOnly ? ViewCulls{} : CullsOf(setup);
        const ViewOcclusion* occlusion = setup.View.Find<ViewOcclusion>();
        const ViewResources* targets = setup.View.Find<ViewResources>();
        if (occlusion && (!occlusion->Done || clear || !targets || depth != targets->Depth))
            culls.Scene = culls.SceneLate = {};
        for (CulledList* list : { &culls.Scene, &culls.SceneLate })
            list->MeshletIndices = list->MeshletArguments = {};
        ReadCulled(pass, culls.Scene);
        ReadCulled(pass, culls.SceneLate);
        ReadCulled(pass, culls.Materials);
        constexpr float transparent[4] = {};
        color = pass.WriteColor(color, clear ? rhi::LoadOp::Clear : rhi::LoadOp::Load, transparent);
        depth = pass.WriteDepth(depth, clear ? rhi::LoadOp::Clear : rhi::LoadOp::Load);
        RenderResources* shared = &resources;
        const RenderViewState* state = view.View;
        const ShaderPassTags filter = tags != 0 ? static_cast<ShaderPassTags>(tags) : ShaderPassTags::Forward;
        const float* viewProjection = clear && view.Smoothed ? view.SteadyViewProjection : view.ViewProjection;
        pass.SetExecute([shared, state, viewProjection, shadow, culls, filter, material, selectedOnly](rg::PassContext& context) {
            const ShadowBinding binding = BindShadows(context, shadow);
            Event event(context.Commands(), "Draw Objects");
            PassSet passSet = PassSet::None;
            rhi::PipelineHandle bound;
            if (!selectedOnly)
                RecordObjectDraws(*shared, context.Commands(), DrawList{ state->MaterialDraws, state->Instances, BindCulled(context, culls.Materials) },
                    viewProjection, false, *state, binding, filter, material, passSet, bound);
            if (ShowsSceneDraws(*shared, *state))
            {
                const RenderWorld& world = shared->WorldOf(*state);
                RecordObjectDraws(*shared, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, culls.Scene) }, viewProjection,
                    HasFlag(state->Flags, RenderViewFlags::HideEditorHidden), *state, binding, filter, material, passSet, bound, selectedOnly);
                if (culls.SceneLate)
                    RecordObjectDraws(*shared, context.Commands(), DrawList{ world.Draws, world.Instances, BindCulled(context, culls.SceneLate) },
                        viewProjection, HasFlag(state->Flags, RenderViewFlags::HideEditorHidden), *state, binding, filter, material, passSet, bound);
            }
        });
    }

    void AddForwardFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external)
    {
        pipeline.Add(xgMakeUnique<LightShadowFeature>(resources));
        pipeline.Add(xgMakeUnique<CullFeature>(resources));
        pipeline.Add(xgMakeUnique<ShadowFeature>(resources));
        pipeline.Add(xgMakeUnique<ViewClearFeature>(resources));
        pipeline.Add(xgMakeUnique<DepthFeature>(resources, external));
        AddGapFeature(pipeline, resources, external, XG_RenderGapBeforeLighting);
        pipeline.Add(xgMakeUnique<ViewDrawsFeature>(resources));
        pipeline.Add(xgMakeUnique<MaterialDrawsFeature>(resources, DrawMode::Forward));
        pipeline.Add(xgMakeUnique<SceneDrawsFeature>(resources, DrawMode::Forward));
        pipeline.Add(xgMakeUnique<SurfacesFeature>(resources));
        pipeline.Add(xgMakeUnique<BounceLightFeature>(resources));
        AddPostFeatures(pipeline, resources, external);
    }

    void AddDeferredFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external)
    {
        pipeline.Add(xgMakeUnique<LightShadowFeature>(resources));
        pipeline.Add(xgMakeUnique<CullFeature>(resources));
        pipeline.Add(xgMakeUnique<ShadowFeature>(resources));
        pipeline.Add(xgMakeUnique<ViewClearFeature>(resources));
        pipeline.Add(xgMakeUnique<ViewDrawsFeature>(resources));
        pipeline.Add(xgMakeUnique<GBufferFeature>(resources));
        AddGapFeature(pipeline, resources, external, XG_RenderGapBeforeLighting);
        pipeline.Add(xgMakeUnique<DeferredLightingFeature>(resources));
        pipeline.Add(xgMakeUnique<BounceLightFeature>(resources));
        pipeline.Add(xgMakeUnique<MaterialDrawsFeature>(resources, DrawMode::ForwardOnly));
        pipeline.Add(xgMakeUnique<SceneDrawsFeature>(resources, DrawMode::ForwardOnly));
        AddPostFeatures(pipeline, resources, external);
    }

}
