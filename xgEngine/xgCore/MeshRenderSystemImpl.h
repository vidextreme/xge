// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <unordered_map>
#include <unordered_set>
#include <vector>
#include "SceneDrawList.h"
#include "xgSceneGraph.h"
#include "xgMeshRenderer.h"
#include "xgRenderer.h"

namespace xg
{
    class FrameSteps;
    class TransformSystem;
    class TransformSystemImpl;

    class MeshRenderSystemImpl : public MeshRenderSystem
    {
        XG_DECLARE_SUBSYSTEM(MeshRenderSystemImpl, MeshRenderSystem)
    public:
        MeshRenderSystemImpl(ComponentDataRegistry* registry, ResourceSystem* resources, TransformSystem* transforms, uint32_t ownerModuleId);
        ~MeshRenderSystemImpl() override;

        void Shutdown() override;
        // Releases every resource and stops listening (the engine calls it before subsystems shut down in any order).
        void Detach();

        DataTypeID GetDataType() const override { return _type; }
        int32_t GetDrawCount() const override { return _drawCount; }
        int32_t GetMaterialDrawCount() const override { return _materialDrawCount; }
        uint64_t ResolveMaterial(ResourceHandle material) override;
        void SetEditorHidden(const ActorID* actors, uint32_t count) override;
        bool IsEditorHidden(ActorID actor) const override { return !_editorHidden.empty() && _editorHidden.count(actor) != 0; }
        void SetEditorMaterialOverride(ActorID actor, const ResourceGUID* material, uint64_t rendererMaterial) override;
        uint64_t CreateRuntimeMesh(uint32_t module, const RuntimeMeshDesc* desc) override;
        uint64_t CreateRuntimeTexture(uint32_t module, const RuntimeTextureDesc* desc) override;
        uint64_t CreateRuntimeMaterial(uint32_t module, const RuntimeMaterialDesc* desc) override;
        bool UpdateRuntimeMaterial(uint32_t module, uint64_t material, const RuntimeMaterialDesc* desc) override;
        bool DestroyRuntimeObject(uint32_t module, RuntimeObjectKind kind, uint64_t id) override;
        bool DrawRuntimeMesh(uint64_t mesh, uint64_t material, const float* world) override;
        void ReleaseRuntimeObjects(uint32_t module) override;
        uint32_t GetRuntimeObjectCount(uint32_t module) const override;
        void SetEditorSelected(const ActorID* actors, uint32_t count) override;
        bool IsEditorSelected(ActorID actor) const override { return !_editorSelected.empty() && _editorSelected.count(actor) != 0; }
        // The editor flags and the layer of an actor's scene draws.
        SceneDrawFlags EditorFlagsOf(ActorID actor) const;
        uint32_t LayerOf(ActorID actor) const { return _graph ? _graph->GetLayer(actor) : 0; }
        // The actors whose editor flags or layer changed since the last Update; AllLayersChanged: any actor's layer may have.
        const std::vector<ActorID>& EditorFlagChanges() const { return _flagChanges; }
        bool AllLayersChanged() const { return _layersUnknown; }
        // Takes the layer changes the scene graph noted, before anything draws this frame.
        void TakeLayerChanges(const SceneGraph* graph);

        // The renderer runtime objects are made with; a change destroys them in the old one first (it must still be alive).
        void SetRenderer(Renderer* renderer);

        // Updates the draws of the mesh renderers that changed, and the frame's runtime draws, once the transforms update.
        // With steps, many changes are built on workers; the result is the same.
        void Update(Renderer* renderer, SceneDrawList& list, FrameSteps* steps = nullptr);

    private:
        // Index 0 is the renderer's Material, 1.. its submesh entries.
        static constexpr uint32_t MaterialCount = MeshRendererMaxSubmeshes + 1;

        struct SlotState
        {
            ResourceGUID ModelGuid = {};
            ResourceHandle Model = 0;
            ResourceGUID MaterialGuids[MaterialCount] = {};
            ResourceHandle Materials[MaterialCount] = {};
            // Its slots in the scene's draw list, and how many of them have a material.
            std::vector<uint32_t> Draws;
            int32_t MaterialDraws = 0;
            uint64_t Pass = 0;
        };

        enum class BuiltKind : uint8_t
        {
            NotDrawn,
            Drawn,
            MainThread,     // has to load something or needs its transform updated
        };

        // Elements per worker batch.
        static constexpr uint32_t BatchSize = 128;
        static constexpr uint32_t SmallestSplit = 512;

        struct BuiltBatch
        {
            std::vector<SceneDraw> Draws;
            std::vector<uint32_t> Counts;
            std::vector<BuiltKind> Kinds;
        };

        struct RuntimeObject
        {
            RuntimeObjectKind Kind;
            uint32_t Module;
            uint64_t Id;
        };

        struct MaterialOverride
        {
            ResourceGUID Material;
            uint64_t RendererMaterial;
        };

        static void OnRemoved(void* user, ActorID actor, uint32_t slot);
        static void OnMoved(void* user, ActorID actor, uint32_t from, uint32_t to);
        static void OnSwapped(void* user, uint32_t a, uint32_t b);

        void ReleaseState(SlotState& state);
        void FreeDraws(SlotState& state);
        // An element's draws, with the index of their material in SlotState::Materials instead of the material.
        void BuildDraws(const MeshRendererData& data, const ModelResourceInfo& model, const float* world, SceneDrawFlags flags, uint32_t layer, std::vector<SceneDraw>& draws) const;
        const ModelResourceInfo* DrawnModel(const SlotState& state, const MeshRendererData& data, bool active) const;
        bool NeedsTrack(const SlotState& state, const MeshRendererData& data) const;
        void UpdateElement(SceneDrawList& list, uint32_t slot, const MeshRendererData& data, ActorID owner, bool active);
        // Main thread: fills in the materials and writes the draws into the list.
        void AssignDraws(SceneDrawList& list, SlotState& state, const MeshRendererData& data, ActorID owner, bool drawn, SceneDraw* draws, size_t count);
        void UpdateOnWorkers(SceneDrawList& list, FrameSteps& steps, const MeshRendererData* elements, const ActorID* owners, uint32_t activeCount);
        void Track(SlotState& state, const MeshRendererData& data);
        void TrackMaterial(SlotState& state, uint32_t index, const ResourceGUID& guid);
        uint64_t DrawMaterial(const SlotState& state, uint32_t index, const ResourceGUID& guid, ActorID owner);
        void ResetAll();
        void DestroyRuntime(const RuntimeObject& object);
        void DestroyAllRuntime();
        RuntimeObject* FindRuntime(RuntimeObjectKind kind, uint64_t id);

        ComponentDataRegistry* _registry = nullptr;
        ResourceSystem* _resources = nullptr;
        TransformSystem* _transforms = nullptr;
        uint32_t _ownerModuleId = 0;
        DataTypeID _type = 0;
        DataPoolListener _listener = {};
        Renderer* _renderer = nullptr;
        ResourceTypeID _modelType = 0;
        ResourceTypeID _materialType = 0;
        std::vector<SlotState> _slots;
        // One element's draws while it updates.
        std::vector<SceneDraw> _draws;
        // Slots of removed elements, freed by the next Update.
        std::vector<uint32_t> _freed;
        std::vector<uint32_t> _runtimeSlots;
        std::vector<uint32_t> _touched;
        // The slots this Update handles, each once.
        std::vector<uint32_t> _work;
        std::vector<BuiltBatch> _built;
        TransformSystemImpl* _worlds = nullptr;
        std::vector<ActorID> _worldChanges;
        std::vector<ActorID> _flagChanges;
        const SceneGraph* _graph = nullptr;
        uint64_t _layerChanges = 0;
        bool _layersUnknown = false;
        std::vector<ActorID> _changedActors;
        uint64_t _resourceVersion = 0;
        uint64_t _pass = 0;
        bool _updateAll = true;
        Renderer* _runtimeRenderer = nullptr;
        std::vector<RuntimeObject> _runtime;
        std::vector<SceneDraw> _runtimeDraws;
        std::unordered_set<ActorID> _editorHidden;
        std::unordered_set<ActorID> _editorSelected;
        std::unordered_map<ActorID, MaterialOverride> _overrides;
        int32_t _drawCount = 0;
        int32_t _materialDrawCount = 0;
    };
}
