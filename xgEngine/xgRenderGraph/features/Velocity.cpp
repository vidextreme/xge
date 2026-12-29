// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/Velocity.h"
#include "features/ExternalFeatures.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg {

    namespace
    {
        // The parameters of pass.velocity.hlsl.
        struct CameraConstants
        {
            uint32_t Inputs[4] = {};
            float ToLast[16] = {};
            float Metrics[4] = {};
        };

        // inverse(now) * last with doubles: the two are nearly the same, and what is left of them is the motion.
        bool FromTo(const float* now, const float* last, float* out)
        {
            double rows[4][8];
            for (int i = 0; i < 4; ++i)
                for (int k = 0; k < 4; ++k)
                {
                    rows[i][k] = now[i * 4 + k];
                    rows[i][4 + k] = last[i * 4 + k];
                }
            for (int column = 0; column < 4; ++column)
            {
                int pivot = column;
                for (int row = column + 1; row < 4; ++row)
                    if (std::abs(rows[row][column]) > std::abs(rows[pivot][column]))
                        pivot = row;
                if (std::abs(rows[pivot][column]) < 1e-30)
                    return false;
                std::swap(rows[pivot], rows[column]);
                const double scale = 1.0 / rows[column][column];
                for (double& value : rows[column])
                    value *= scale;
                for (int row = 0; row < 4; ++row)
                {
                    const double factor = row == column ? 0.0 : rows[row][column];
                    for (int k = 0; factor != 0.0 && k < 8; ++k)
                        rows[row][k] -= factor * rows[column][k];
                }
            }
            for (int i = 0; i < 4; ++i)
                for (int k = 0; k < 4; ++k)
                    out[i * 4 + k] = static_cast<float>(rows[i][4 + k]);
            return true;
        }

        // Whether the instance's bounds lie outside one plane of the view.
        bool Outside(const rg::GpuInstance& instance, const float* m)
        {
            if ((instance.Flags & rg::InstanceNoBounds) != 0)
                return false;
            uint32_t outside = 0x1Fu;
            for (int corner = 0; corner < 8 && outside != 0; ++corner)
            {
                float clip[4];
                for (int k = 0; k < 4; ++k)
                    clip[k] = m[12 + k] + ((corner & 1) ? instance.BoundsMax[0] : instance.BoundsMin[0]) * m[k]
                        + ((corner & 2) ? instance.BoundsMax[1] : instance.BoundsMin[1]) * m[4 + k] + ((corner & 4) ? instance.BoundsMax[2] : instance.BoundsMin[2]) * m[8 + k];
                outside &= (clip[0] < -clip[3] ? 1u : 0u) | (clip[0] > clip[3] ? 2u : 0u) | (clip[1] < -clip[3] ? 4u : 0u) | (clip[1] > clip[3] ? 8u : 0u)
                    | (clip[2] < 0.0f ? 16u : 0u);
            }
            return outside != 0;
        }

        // Draws the instances of a list that moved, one instanced draw per mesh.
        void RecordMoved(const RenderResources& resources, rhi::CommandList& commands, const rg::GpuScene& scene, const ViewData& view, bool skipEditorHidden,
            shaders::DrawConstants& constants, bool& bound)
        {
            thread_local std::vector<std::pair<uint32_t, uint32_t>> _items;
            _items.clear();
            const std::vector<rg::GpuInstance>& instances = scene.Mirror();
            for (const uint32_t slot : scene.Moved())
            {
                if (slot >= instances.size())
                    continue;
                const rg::GpuInstance& instance = instances[slot];
                if (!resources.FindMesh(instance.Mesh) || (skipEditorHidden && (instance.Flags & static_cast<uint32_t>(SceneDrawFlags::EditorHidden)) != 0)
                    || Outside(instance, view.ViewProjection))
                    continue;
                _items.emplace_back(instance.Mesh, slot);
            }
            rhi::TransientSlice list;
            if (_items.empty() || scene.BufferIndex() == rhi::InvalidBindless || !resources.Device->AllocateTransient(_items.size() * sizeof(uint32_t), 16, list))
                return;
            std::sort(_items.begin(), _items.end());
            uint32_t* slots = reinterpret_cast<uint32_t*>(list.Cpu);
            for (size_t i = 0; i < _items.size(); ++i)
                slots[i] = _items[i].second;
            constants.InstanceBuffer = scene.BufferIndex();
            constants.ListBuffer = resources.Device->BufferIndex(list.Buffer);
            if (constants.ListBuffer == rhi::InvalidBindless)
                return;
            if (!bound)
                commands.BindPipeline(resources.SceneVelocityPipeline);
            bound = true;
            for (size_t first = 0; first < _items.size();)
            {
                size_t end = first + 1;
                while (end < _items.size() && _items[end].first == _items[first].first)
                    ++end;
                const RenderMesh& mesh = *resources.FindMesh(_items[first].first);
                constants.ListOffset = static_cast<uint32_t>(list.Offset + first * sizeof(uint32_t));
                commands.BindVertexBuffer(mesh.Vertices, 0);
                commands.BindIndexBuffer(mesh.Indices, 0, mesh.Format);
                commands.PushConstants(&constants, sizeof(constants));
                commands.DrawIndexed(mesh.IndexCount, 0, 0, static_cast<uint32_t>(end - first));
                first = end;
            }
        }
    }

    void AddVelocity(rg::ViewSetup& setup, RenderResources& resources)
    {
        const ViewData* view = setup.View.Find<ViewData>();
        const ViewResources* targets = setup.View.Find<ViewResources>();
        if (!view || !targets || !targets->Depth || !resources.CameraVelocityPipeline || !resources.SceneVelocityPipeline || view->View->Width == 0 || view->View->Height == 0)
            return;
        const RenderViewState* state = view->View;
        CameraConstants constants;
        if (!FromTo(view->ViewProjection, view->LastViewProjection, constants.ToLast))
            return;
        constants.Metrics[0] = 1.0f / static_cast<float>(state->Width);
        constants.Metrics[1] = 1.0f / static_cast<float>(state->Height);
        constants.Metrics[2] = view->Shift[0] * 0.5f;
        constants.Metrics[3] = view->Shift[1] * -0.5f;
        const rg::TextureRef depth = targets->Depth;
        rg::TextureInfo info;
        info.Name = "View Velocity";
        info.Size = rg::SizeMode::Absolute;
        info.Width = state->Width;
        info.Height = state->Height;
        info.Format = RenderResources::VelocityFormat;
        rg::PassBuilder camera = setup.Graph.AddPass("View.Velocity");
        camera.SetGroup(view->Group);
        camera.Read(depth);
        rg::TextureRef velocity = camera.WriteColor(camera.CreateTexture(info), rhi::LoadOp::DontCare);
        camera.SetExecute([pipeline = resources.CameraVelocityPipeline, constants, depth](rg::PassContext& context) {
            CameraConstants values = constants;
            values.Inputs[0] = context.BindlessIndex(depth);
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&values, sizeof(values));
            commands.Draw(3);
        });

        const RenderWorld& world = resources.WorldOf(*state);
        const bool scene = (state->World != 0 || !HasFlag(state->Flags, RenderViewFlags::HideSceneDraws)) && !world.Instances.Moved().empty();
        if (scene || !state->Instances.Moved().empty())
        {
            rg::PassBuilder moved = setup.Graph.AddPass("View.Velocity.Moved");
            moved.SetGroup(view->Group);
            moved.Read(depth);
            velocity = moved.WriteColor(velocity, rhi::LoadOp::Load);
            moved.SetExecute([shared = &resources, view, state, constants, depth, scene](rg::PassContext& context) {
                rhi::TransientSlice last;
                if (!shared->Device->AllocateTransient(sizeof(view->LastViewProjection), 16, last))
                    return;
                std::memcpy(last.Cpu, view->LastViewProjection, sizeof(view->LastViewProjection));
                shaders::DrawConstants draw = {};
                std::memcpy(draw.ViewProjection, view->ViewProjection, sizeof(draw.ViewProjection));
                const uint32_t inputs[3] = { shared->Device->BufferIndex(last.Buffer), static_cast<uint32_t>(last.Offset), context.BindlessIndex(depth) };
                if (inputs[0] == rhi::InvalidBindless)
                    return;
                std::memcpy(draw.WorldRows, inputs, sizeof(inputs));
                std::memcpy(draw.WorldRows + 4, constants.Metrics, sizeof(constants.Metrics));
                bool bound = false;
                if (scene)
                    RecordMoved(*shared, context.Commands(), shared->WorldOf(*state).Instances, *view, HasFlag(state->Flags, RenderViewFlags::HideEditorHidden), draw, bound);
                RecordMoved(*shared, context.Commands(), state->Instances, *view, false, draw, bound);
            });
        }
        setup.View.Get<ExternalSlots>().Entries.emplace_back(VelocityEntry, velocity);
    }

    rg::TextureRef VelocityOf(rg::ViewSetup& setup)
    {
        if (const ExternalSlots* slots = setup.View.Find<ExternalSlots>())
            for (const auto& entry : slots->Entries)
                if (entry.first == VelocityEntry)
                    return entry.second;
        return {};
    }

}
