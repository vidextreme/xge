// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "EditorKernel.h"
#include "xgEngine.h"
#include "xgScriptHost.h"
#include "xgScriptModule.h"
#include "xgMemberCallback.h"
#include "xgEventDispatcher.h"
#include "xgListenerBinding.h"
#include "xgMessenger.h"
#include "xgRoute.h"
#include "xgCodecRegistry.h"
#include "xgSceneGraph.h"
#include "xgSceneGraphFactory.h"
#include "xgActorRegistry.h"

#include "xgEngineDef.h"
#include "xgEngineDef.generated.h"

#include "xgHierarchyNode.h"
#include "xgVec3.h"
#include "xgImage.h"
#include "xgImUI.h"
#include "NativeTestWindow.h"
#include "SceneViewWindow.h"
#include "EditorSceneViewExports.h"
#include "xgPlatformServices.h"
#include "xgUIHostSession.h"
#include <limits>
#include <cstring>

namespace xg
{
    //
    // ------------------------------------------------------------
    // EditorKernelModule
    // ------------------------------------------------------------
    //

    EditorKernelModule::EditorKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group)
        : ScriptModule(id, moduleID, host, group)
    {}

    EditorKernelModule::~EditorKernelModule()
    {
        Shutdown();
    }

    static const xg::FieldSchema TestFields[] =
    {
        { "Health", "Int32", xg::ValueType::Int32, 0, sizeof(int32_t), alignof(int32_t), {nullptr} },
        { "Name",   "String", xg::ValueType::String, 0, sizeof(const char*), alignof(const char*), {nullptr} }
    };

    static const xg::TypeSchema TestSchema =
    {
        "TestType",
        1,
        false,              // IMPORTANT: dynamic layout
        TestFields,
        2,
        0,
        0
    };

    bool EditorKernelModule::Init(ScriptEngine* engine)
    {
        if (!engine)
            return false;

        _engine = engine;
        if (const EngineConfig* config = engine->GetEngineConfig())
        {
            _editorShell = config->EditorUI;
            _multiViewport = config->EditorMultiViewport;
            _standalone = config->StandalonePanel && *config->StandalonePanel;
            if (_standalone)
                _editorShell = false;
        }

        //
        // Editor UI setup
        //
        InitUI();

        //xg::TypeRegistry::Register(&xg::TypeInfo<PlayerState>::Instance);

        CodecRegistry* registry = _host->GetCodecRegistry();

        // Register generic JSON codec
        //registry

        PlayerState state{ 100, 10.0f, 20.0f };

        // Broadcast to all modules
        //const TypeSchema* schema =
            //engine->GetTypeRegistry()->Get("*");

        /*ScriptMessage msg{};
        registry->Encode("PlayerState", PayloadMode::JSON, &state, schema, msg);

        printf("Encoded JSON: %s\n", msg.Payload);

        PlayerState dst{};
        registry->Decode("PlayerState", PayloadMode::JSON, msg, schema, &dst);*/

        auto obj = _engine->CreateDynamic(&TestSchema);

        obj->FindField("Health")->Value.Int32Value = 150;
        obj->FindField("Name")->Value.StringValue = "John";
        
        xg::ScriptMessage msg;
        msg.Payload = nullptr;
        msg.PayloadSize = 0;
        msg.SourceID = GetModuleId();
        bool ok = registry->Encode("TestType", obj.get(), &TestSchema, msg);

        if (!ok)
            printf("Encode failed\n");
        else
        {
            printf("Encoded JSON (%d bytes):\n", msg.PayloadSize);
            fwrite(msg.Payload, 1, msg.PayloadSize, stdout);
            printf("\n");
        }

		//TODO release dynamic object

        _engine->GetSubsystem<Messenger>(this)->SendToAll(msg);
        return true;
    }

    void EditorKernelModule::Shutdown()
    {
        if (!_isValid)
            return;

        //
        // Shutdown editor UI
        //
        ShutdownUI();

        //
        // Remove managed editor module
        //
        if (_engine && _engine->GetScriptModule(EditorModuleId))
            _engine->RemoveScriptModule(EditorModuleId);
        SetSceneViewRenderer(nullptr);

        _engine = nullptr;
        _isValid = false;
    }

    //
    // ------------------------------------------------------------
    // Update
    // ------------------------------------------------------------
    //
    void EditorKernelModule::Update(float dt)
    {
        if (_uiHost)
            _uiHost->Frame(dt);
    }

    SceneGraph* EditorKernelModule::GetSceneGraph()
    {
        return _engine->GetSubsystem<SceneGraph>(this);
    }

    //
    // ------------------------------------------------------------
    // Editor UI Init / Shutdown
    // ------------------------------------------------------------
    //
    void EditorKernelModule::InitUI()
    {
        auto* engine = static_cast<Engine*>(_engine);
        engine->ReportStartup("Starting UI host", "xgImUIKit.dll", std::numeric_limits<float>::quiet_NaN());
        UIHostOptions options;
        options.EditorShell = _editorShell;
        options.CustomFrame = _standalone;
        options.MultiViewport = _multiViewport;
        options.LayoutFile = "";
        auto host = xgMakeUnique<UIHostSession>();
        if (!host->Start(*engine, options))
        {
            xg::Log(xg::MessageType::Error, "EditorKernel: editor UI disabled");
            return;
        }
        _uiHost = std::move(host);

        _nativeTestWindow = xgMakeUnique<NativeTestWindow>();
        _nativeFloatingWindow = xgMakeUnique<NativeFloatingWindow>();

        SetSceneViewRenderer(engine->Renderer.valid() ? engine->Renderer.get() : nullptr);
        const float clearA[3] = { 0.16f, 0.18f, 0.22f };
        const float clearB[3] = { 0.22f, 0.17f, 0.15f };
        const bool outside = TestFloatOutside();
        _sceneViewWindows[0] = xgMakeUnique<SceneViewWindow>("Scene View 1", "Tests/Scene View 1",
            outside ? Rect::FromXYWH(-200.0f, 400.0f, 400.0f, 280.0f) : Rect::FromXYWH(20.0f, 330.0f, 400.0f, 300.0f), 0.6f, clearA, outside);
        _sceneViewWindows[1] = xgMakeUnique<SceneViewWindow>("Scene View 2", "Tests/Scene View 2", Rect::FromXYWH(440.0f, 330.0f, 400.0f, 300.0f), 2.4f, clearB);
    }

    void EditorKernelModule::ShutdownUI()
    {
        if (!_uiHost)
            return;

        for (auto& window : _sceneViewWindows)
            window.reset();
        _nativeFloatingWindow.reset();
        _nativeTestWindow.reset();
        _uiHost->Stop();
        _uiHost.reset();
    }

    void EditorKernelModule::OnMessage(const ScriptMessage& msg)
    {    
        if (!_engine || !msg.TypeName || std::strcmp(msg.TypeName, TestSchema.Name) != 0 || !msg.Payload || msg.PayloadSize <= 0)
            return;

		xg::CodecRegistry* codecs = _host->GetCodecRegistry();
        auto obj2 = _engine->CreateDynamic(&TestSchema);

        bool ok2 = codecs->Decode("TestType", msg, &TestSchema, obj2.get());

        if (!ok2)
            printf("Decode failed\n");
        else
        {
            printf("Decoded Health = %d\n", obj2->FindField("Health")->Value.Int32Value);
            printf("Decoded Name   = %s\n", obj2->FindField("Name")->Value.StringValue);
        }
    }
}

//
// ------------------------------------------------------------
// ScriptHostNative factory
// ------------------------------------------------------------
//
extern "C"
XG_MODULE_EXPORT xg::ScriptModule* XG_CreateScriptModule(const char* id, int moduleID, xg::ScriptHost* host, const char* group)
{
    if (host && host->GetEngine())
        xg::SetLogger(host->GetEngine()->GetLogger());
    xg::SetLogModule(id);
    return new xg::EditorKernelModule(id, moduleID, host, group);
}
