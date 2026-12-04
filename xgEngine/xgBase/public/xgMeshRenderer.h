// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgComponentData.h"
#include "xgResources.h"

namespace xg
{
    XG_ENUM(flags)
    enum class MeshRendererFlags : uint32_t
    {
        None = 0,
        Hidden = 1u << 0,
    };

    XG_ENUM(flags)
    enum class MeshRendererSubmeshFlags : uint32_t
    {
        None = 0,
        // The submesh isn't drawn.
        Hidden = 1u << 0,
    };

    // One submesh's setting, keyed by the submesh item GUID of the model's meta: its material (zero = the default
    // material) and whether it is drawn.
    XG_SERIALIZABLE(managed)
    struct MeshRendererSubmesh
    {
        ResourceGUID Submesh;
        XG_FIELD(type = AssetReference)
        ResourceGUID Material;
        MeshRendererSubmeshFlags Flags;
        uint32_t Reserved[3];
    };
    static_assert(sizeof(MeshRendererSubmesh) == 48, "MeshRendererSubmesh is mirrored in managed code");

    inline constexpr uint32_t MeshRendererMaxSubmeshes = 8;

    // A mesh drawer: an imported model asset drawn with materials (zero GUIDs = nothing / the default material).
    // Submeshes[0..SubmeshCount) set a material per submesh or hide it; a submesh without an entry draws with Material.
    // Lives in the "xg.MeshRenderer" pool, so components of any module (CoreCLR, NativeAOT, native) can draw.
    XG_SERIALIZABLE(managed, key = "xg.MeshRenderer")
    struct MeshRendererData
    {
        XG_FIELD(type = AssetReference, asset = mesh)
        ResourceGUID Model;
        XG_FIELD(type = AssetReference, asset = material)
        ResourceGUID Material;
        MeshRendererFlags Flags;
        uint32_t SubmeshCount;
        XG_FIELD(name = Submesh)
        MeshRendererSubmesh Submeshes[MeshRendererMaxSubmeshes];
    };
    static_assert(sizeof(MeshRendererData) == 424, "MeshRendererData is mirrored in managed code");

    inline constexpr const char* MeshRendererDataKey = "xg.MeshRenderer";

    // Geometry, textures and materials made from data at run time (C# Mesh, RuntimeTexture, RuntimeMaterial). Each desc
    // starts with its Size; later members may be appended.
    enum class RuntimeObjectKind : uint32_t
    {
        Mesh = 1,
        Texture = 2,
        Material = 3,
    };

    // Vertices are RuntimeMeshVertexSize-byte scene.lit vertices (position, normal, tangent xyzw, uv, RGBA8 colour in
    // sRGB), indices a 32-bit triangle list.
    inline constexpr uint32_t RuntimeMeshVertexSize = 52;

    struct RuntimeMeshDesc
    {
        uint32_t Size;
        uint32_t VertexCount;
        const void* Vertices;
        uint32_t IndexCount;
        uint32_t Reserved;
        const uint32_t* Indices;
    };

    enum class RuntimeTextureFlags : uint32_t
    {
        None = 0,
        // The pixels are sRGB colour (sampled as linear).
        SRGB = 1u << 0,
    };

    // Width x Height RGBA8 pixels, tightly packed rows, one mip.
    struct RuntimeTextureDesc
    {
        uint32_t Size;
        uint32_t Width;
        uint32_t Height;
        RuntimeTextureFlags Flags;
        const void* Pixels;
    };

    // A surface shader (its renderer shader, as a "shader" resource gives it), its XGMaterial values and textures t0..t3
    // (renderer textures: runtime ones or a texture resource's; 0 = white).
    struct RuntimeMaterialDesc
    {
        uint32_t Size;
        uint32_t Reserved;
        uint64_t Shader;
        uint64_t Textures[4];
        float Params[16];
    };

    // Draws every element of the "xg.MeshRenderer" pool: it acquires each element's model and material resources (and
    // follows changes and rebuilt assets), places the model's parts with the actor's transform (identity without one)
    // and hands the list to the renderer's scene draws once a frame, in edit mode too. Main thread only.
    class MeshRenderSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(MeshRenderSystem)

    public:
        virtual ~MeshRenderSystem() = default;

        virtual DataTypeID GetDataType() const = 0;
        // Draws handed to the renderer last frame, and how many of them had their material resolved.
        virtual int32_t GetDrawCount() const = 0;
        virtual int32_t GetMaterialDrawCount() const = 0;

        // The renderer material of a Ready "material" resource, as the scene draws it (0 until its shader and textures
        // are loaded). Main thread only.
        virtual uint64_t ResolveMaterial(ResourceHandle material) = 0;

        // Replaces the actors hidden in the editor: their scene draws (mesh renderers and object drivers) get
        // SceneDrawFlags::EditorHidden, which the Scene view skips. Main thread only.
        virtual void SetEditorHidden(const ActorID* actors, uint32_t count) = 0;
        virtual bool IsEditorHidden(ActorID actor) const = 0;

        // Editor preview of an unsaved material: the actor's parts that draw this material GUID draw rendererMaterial
        // instead. A zero rendererMaterial (or null material) removes the actor's override. Main thread only.
        virtual void SetEditorMaterialOverride(ActorID actor, const ResourceGUID* material, uint64_t rendererMaterial) = 0;

        // Runtime objects belong to the module that made them: destroyed explicitly, with the module, or when the
        // renderer changes (their ids then stop working). They return the renderer's id (0 on failure); a runtime
        // texture's id is also an ImUI texture id. Main thread only.
        virtual uint64_t CreateRuntimeMesh(uint32_t module, const RuntimeMeshDesc* desc) = 0;
        virtual uint64_t CreateRuntimeTexture(uint32_t module, const RuntimeTextureDesc* desc) = 0;
        virtual uint64_t CreateRuntimeMaterial(uint32_t module, const RuntimeMaterialDesc* desc) = 0;
        virtual bool UpdateRuntimeMaterial(uint32_t module, uint64_t material, const RuntimeMaterialDesc* desc) = 0;
        virtual bool DestroyRuntimeObject(uint32_t module, RuntimeObjectKind kind, uint64_t id) = 0;
        // Draws a runtime mesh this frame (call it every frame it should show) with a renderer material (a runtime one,
        // ResolveMaterial's, or 0 for the default look); world is row-major for row vectors. False for an unknown mesh.
        virtual bool DrawRuntimeMesh(uint64_t mesh, uint64_t material, const float* world) = 0;
        // Destroys every runtime object of a module (the engine calls it when the module goes away).
        virtual void ReleaseRuntimeObjects(uint32_t module) = 0;
        virtual uint32_t GetRuntimeObjectCount(uint32_t module) const = 0;

        // Replaces the actors selected in the editor: their scene draws (mesh renderers and object drivers) get
        // SceneDrawFlags::EditorSelected, which the selection outline draws. Main thread only.
        virtual void SetEditorSelected(const ActorID* actors, uint32_t count) = 0;
        virtual bool IsEditorSelected(ActorID actor) const = 0;
    };
}
