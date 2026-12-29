// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgChunkFile.h"
#include "xgLog.h"
#include "xgRenderer.h"
#include "xgResources.h"
#include "xgMeshRenderer.h"
#include "xgLights.h"
#include "xgArchetypeDriver.h"
#include "xgSceneDriver.h"
#include <cstring>
#include "xgScriptEngine.h"

namespace
{
    xg::ResourceSystem* ResourcesOf(xg::ScriptEngine* engine)
    {
        return engine ? engine->GetSubsystem<xg::ResourceSystem>() : nullptr;
    }

    bool LoadTestResource(const xg::ResourceID* id, void*, void** outData)
    {
        char text[xg::ResourceIDTextCapacity] = {};
        xg::FormatResourceID(id, text, xg::ResourceIDTextCapacity);
        if (id->File.Hi == UINT64_MAX)
            return false;
        xg::Log(xg::MessageType::Info, "[Resources] test load %s", text);
        *outData = new xg::ResourceID(*id);
        return true;
    }

    void UnloadTestResource(void* data, void*)
    {
        auto* id = static_cast<xg::ResourceID*>(data);
        char text[xg::ResourceIDTextCapacity] = {};
        xg::FormatResourceID(id, text, xg::ResourceIDTextCapacity);
        xg::Log(xg::MessageType::Info, "[Resources] test unload %s", text);
        delete id;
    }
}

XG_MODULE_EXPORT bool XG_ResourceParseID(const char* text, xg::ResourceID* outId)
{
    return xg::ParseResourceID(text, outId);
}

XG_MODULE_EXPORT int32_t XG_ResourceFormatID(const xg::ResourceID* id, char* buffer, int32_t capacity)
{
    return xg::FormatResourceID(id, buffer, capacity);
}

XG_MODULE_EXPORT int32_t XG_ChunkFileValidate(const void* data, uint64_t size)
{
    return static_cast<int32_t>(xg::ValidateChunkFile(data, size));
}

XG_MODULE_EXPORT bool XG_ChunkFileFind(const void* data, uint64_t size, const xg::ResourceGUID* item, uint32_t type, uint64_t* outOffset, uint64_t* outSize)
{
    xg::ChunkView chunk;
    if (!outOffset || !outSize || !xg::FindChunk(data, size, item, type, &chunk))
        return false;
    *outOffset = chunk.Offset;
    *outSize = chunk.Size;
    return true;
}

XG_MODULE_EXPORT uint32_t XG_ResourceFindType(xg::ScriptEngine* engine, const char* name)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources ? resources->FindType(name) : 0;
}

XG_MODULE_EXPORT uint64_t XG_ResourceAcquire(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t type, const xg::ResourceID* id)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources ? resources->Acquire(moduleId, type, id) : 0;
}

XG_MODULE_EXPORT bool XG_ResourceAddRef(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources && resources->AddRef(moduleId, handle);
}

XG_MODULE_EXPORT bool XG_ResourceRelease(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources && resources->Release(moduleId, handle);
}

XG_MODULE_EXPORT int32_t XG_ResourceGetState(xg::ScriptEngine* engine, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return static_cast<int32_t>(resources ? resources->GetState(handle) : xg::ResourceState::Invalid);
}

XG_MODULE_EXPORT int32_t XG_ResourceWait(xg::ScriptEngine* engine, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return static_cast<int32_t>(resources ? resources->Wait(handle) : xg::ResourceState::Invalid);
}

// Reads <source>/<file guid>.<extension> from the mounted data sources into a blob freed with XG_ResourceFreeBlob.
XG_MODULE_EXPORT bool XG_ResourceReadFile(xg::ScriptEngine* engine, const xg::ResourceGUID* file, const char* extension, void** outData, uint64_t* outSize)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || !file || !extension || !outData || !outSize)
        return false;
    xg::ResourceBlob blob = {};
    if (!resources->ReadFile(file, extension, &blob))
        return false;
    *outData = blob.Data;
    *outSize = blob.Size;
    return true;
}

XG_MODULE_EXPORT void XG_ResourceFreeBlob(xg::ScriptEngine* engine, void* data, uint64_t size)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || !data)
        return;
    xg::ResourceBlob blob = {};
    blob.Data = data;
    blob.Size = size;
    resources->FreeBlob(&blob);
}

XG_MODULE_EXPORT uint32_t XG_ResourceInvalidate(xg::ScriptEngine* engine, const char* fileGuid)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    xg::ResourceGUID file = {};
    if (!resources || !fileGuid || !xg::ParseResourceGUID(fileGuid, std::strlen(fileGuid), &file))
        return 0;
    return resources->Invalidate(&file);
}

// Draws the mesh render system handed to the renderer last frame, and how many had their material resolved.
XG_MODULE_EXPORT int32_t XG_MeshRenderStats(xg::ScriptEngine* engine, uint32_t moduleId, int32_t* outMaterialDraws)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr;
    if (outMaterialDraws)
        *outMaterialDraws = system ? system->GetMaterialDrawCount() : 0;
    return system ? system->GetDrawCount() : 0;
}

// Lights the light system handed to the renderer last frame (ambient lights included).
XG_MODULE_EXPORT int32_t XG_LightStats(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::LightSystem* system = engine ? engine->GetSubsystem<xg::LightSystem>(moduleId) : nullptr;
    return system ? system->GetLightCount() : 0;
}

// Replaces the actors hidden in the editor (their scene draws are skipped by the Scene view).
XG_MODULE_EXPORT void XG_MeshRenderSetEditorHidden(xg::ScriptEngine* engine, uint32_t moduleId, const uint64_t* actors, uint32_t count)
{
    if (xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr)
        system->SetEditorHidden(actors, actors ? count : 0);
}

// Replaces the actors selected in the editor (their scene draws are what the selection outline draws).
XG_MODULE_EXPORT void XG_MeshRenderSetEditorSelected(xg::ScriptEngine* engine, uint32_t moduleId, const uint64_t* actors, uint32_t count)
{
    if (xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr)
        system->SetEditorSelected(actors, actors ? count : 0);
}

// Editor preview of an unsaved material on one actor's mesh renderer (null material or 0 removes it).
XG_MODULE_EXPORT void XG_MeshRenderSetEditorOverride(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const xg::ResourceGUID* material, uint64_t rendererMaterial)
{
    if (xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr)
        system->SetEditorMaterialOverride(actor, material, rendererMaterial);
}

// Runtime meshes, textures and materials made from data (xg::MeshRenderSystem): owned by the calling module.
XG_MODULE_EXPORT uint64_t XG_RuntimeMeshCreate(xg::ScriptEngine* engine, uint32_t module, const xg::RuntimeMeshDesc* desc)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system ? system->CreateRuntimeMesh(module, desc) : 0;
}

XG_MODULE_EXPORT uint64_t XG_RuntimeTextureCreate(xg::ScriptEngine* engine, uint32_t module, const xg::RuntimeTextureDesc* desc)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system ? system->CreateRuntimeTexture(module, desc) : 0;
}

XG_MODULE_EXPORT uint64_t XG_RuntimeMaterialCreate(xg::ScriptEngine* engine, uint32_t module, const xg::RuntimeMaterialDesc* desc)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system ? system->CreateRuntimeMaterial(module, desc) : 0;
}

XG_MODULE_EXPORT int32_t XG_RuntimeMaterialUpdate(xg::ScriptEngine* engine, uint32_t module, uint64_t material, const xg::RuntimeMaterialDesc* desc)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system && system->UpdateRuntimeMaterial(module, material, desc) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_RuntimeObjectDestroy(xg::ScriptEngine* engine, uint32_t module, uint32_t kind, uint64_t id)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system && system->DestroyRuntimeObject(module, static_cast<xg::RuntimeObjectKind>(kind), id) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_RuntimeObjectCount(xg::ScriptEngine* engine, uint32_t module)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(module) : nullptr;
    return system ? system->GetRuntimeObjectCount(module) : 0;
}

// Draws a runtime mesh this frame; world is 16 floats, row-major for row vectors.
XG_MODULE_EXPORT int32_t XG_RuntimeMeshDraw(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t mesh, uint64_t material, const float* world)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr;
    return system && system->DrawRuntimeMesh(mesh, material, world) ? 1 : 0;
}

// Draws the archetype drive system added last frame, and how many object instances were ready.
XG_MODULE_EXPORT int32_t XG_ArchetypeDriveStats(xg::ScriptEngine* engine, uint32_t moduleId, int32_t* outReady)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    if (outReady)
        *outReady = system ? system->GetReadyCount() : 0;
    return system ? system->GetDrawCount() : 0;
}

// World matrix (16 floats) of the named node of an actor's object (exposed proxies first).
XG_MODULE_EXPORT bool XG_ArchetypeDriverGetNodeWorld(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const char* name, float* outWorld)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    return system && system->GetNodeWorld(static_cast<xg::ActorID>(actor), name, outWorld);
}

// The Composition Actor of a driver actor by Object name (0 when none).
XG_MODULE_EXPORT uint64_t XG_ArchetypeDriverGetActor(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t driver, const char* name)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    return system ? system->GetCompositionActor(static_cast<xg::ActorID>(driver), name) : 0;
}

// The driver actor owning a Composition Actor (0 when the actor isn't one).
XG_MODULE_EXPORT uint64_t XG_ArchetypeDriverGetOwner(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    return system ? system->GetCompositionOwner(static_cast<xg::ActorID>(actor)) : 0;
}

// Takes the next spawned Composition Actor waiting for its authored components (see ArchetypeDriveSystem::TakeSpawned).
XG_MODULE_EXPORT int32_t XG_ArchetypeDriverTakeSpawned(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t* outActor, char* json, int32_t capacity)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    xg::ActorID actor = 0;
    const int32_t length = system ? system->TakeSpawned(&actor, json, capacity) : -1;
    if (outActor)
        *outActor = actor;
    return length;
}

// The submesh item GUID of a part of a Ready "model" resource.
XG_MODULE_EXPORT bool XG_ResourceGetModelPartItem(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle, int32_t index, xg::ResourceGUID* outItem)
{
    xg::ArchetypeDriveSystem* system = engine ? engine->GetSubsystem<xg::ArchetypeDriveSystem>(moduleId) : nullptr;
    return system && system->GetModelPartItem(static_cast<xg::ResourceHandle>(handle), index, outItem);
}

// The renderer shader of a Ready "shader" resource (0 otherwise).
XG_MODULE_EXPORT uint64_t XG_ResourceGetShader(xg::ScriptEngine* engine, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || resources->FindType(xg::ShaderResourceType) == 0)
        return 0;
    const auto* info = static_cast<const xg::ShaderResourceInfo*>(resources->GetData(handle));
    return info ? info->ShaderId : 0;
}

// The renderer material of a Ready "material" resource (0 until its shader and textures are loaded).
XG_MODULE_EXPORT uint64_t XG_ResourceResolveMaterial(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t handle)
{
    xg::MeshRenderSystem* system = engine ? engine->GetSubsystem<xg::MeshRenderSystem>(moduleId) : nullptr;
    return system ? system->ResolveMaterial(handle) : 0;
}

XG_MODULE_EXPORT bool XG_ResourceIsStale(xg::ScriptEngine* engine, uint64_t handle)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return !resources || resources->IsStale(handle);
}

XG_MODULE_EXPORT uint32_t XG_ResourceAddDirectorySource(xg::ScriptEngine* engine, uint32_t moduleId, const char* root)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources ? resources->AddDirectorySource(moduleId, root) : 0;
}

XG_MODULE_EXPORT bool XG_ResourceRemoveSource(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t source)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    return resources && resources->RemoveSource(moduleId, source);
}

// Copies the TextureResourceInfo of a Ready "texture" resource. False for other types or states.
XG_MODULE_EXPORT bool XG_ResourceGetTexture(xg::ScriptEngine* engine, uint64_t handle, xg::TextureResourceInfo* outInfo)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || !outInfo)
        return false;
    const xg::ResourceTypeID type = resources->FindType(xg::TextureResourceType);
    const auto* info = static_cast<const xg::TextureResourceInfo*>(resources->GetData(handle));
    if (type == 0 || !info)
        return false;
    *outInfo = *info;
    return true;
}

// The loaded "texture" resource with this renderer texture: its ID and its info. False when no resource made the texture.
XG_MODULE_EXPORT bool XG_ResourceFindTexture(xg::ScriptEngine* engine, uint64_t textureId, xg::ResourceID* outId, xg::TextureResourceInfo* outInfo)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || textureId == 0 || !outId || !outInfo)
        return false;
    const auto matches = [](const void* data, const void* user) {
        return static_cast<const xg::TextureResourceInfo*>(data)->TextureId == *static_cast<const uint64_t*>(user);
    };
    const xg::ResourceTypeID type = resources->FindType(xg::TextureResourceType);
    const xg::ResourceHandle handle = type != 0 ? resources->FindLoaded(type, matches, &textureId, outId) : 0;
    const auto* info = handle != 0 ? static_cast<const xg::TextureResourceInfo*>(resources->GetData(handle)) : nullptr;
    if (!info)
        return false;
    *outInfo = *info;
    return true;
}

// The actors that own slots of the scene's draws (0 for one without).
XG_MODULE_EXPORT void XG_SceneDrawOwners(xg::ScriptEngine* engine, uint32_t moduleId, const uint32_t* slots, uint64_t* actors, uint32_t count)
{
    if (const xg::SceneDriver* driver = engine ? engine->GetSubsystem<xg::SceneDriver>(moduleId) : nullptr)
        driver->GetDrawOwners(slots, actors, count);
}

// Copies the summary of a Ready "model" resource. False for other types or states.
XG_MODULE_EXPORT bool XG_ResourceGetModel(xg::ScriptEngine* engine, uint64_t handle, xg::ModelResourceInfo* outInfo)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || !outInfo || resources->FindType(xg::ModelResourceType) == 0)
        return false;
    const auto* info = static_cast<const xg::ModelResourceInfo*>(resources->GetData(handle));
    if (!info)
        return false;
    *outInfo = *info;
    outInfo->Parts = nullptr;
    return true;
}

XG_MODULE_EXPORT bool XG_ResourceGetModelPart(xg::ScriptEngine* engine, uint64_t handle, int32_t index, xg::ModelPartInfo* outPart)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources || !outPart || resources->FindType(xg::ModelResourceType) == 0)
        return false;
    const auto* info = static_cast<const xg::ModelResourceInfo*>(resources->GetData(handle));
    if (!info || index < 0 || index >= info->PartCount || !info->Parts)
        return false;
    *outPart = info->Parts[index];
    return true;
}

// Test hook: an in-memory type that logs its loads and unloads. IDs whose file GUID starts with 16 'f' digits fail to load.
XG_MODULE_EXPORT uint32_t XG_ResourceRegisterTestType(xg::ScriptEngine* engine, uint32_t moduleId, const char* name)
{
    xg::ResourceSystem* resources = ResourcesOf(engine);
    if (!resources)
        return 0;
    xg::SetLogger(engine->GetLogger());
    const xg::ResourceTypeDesc desc{ name, &LoadTestResource, &UnloadTestResource, nullptr };
    return resources->RegisterType(moduleId, &desc);
}
