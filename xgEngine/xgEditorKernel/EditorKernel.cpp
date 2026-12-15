// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "EditorKernel.h"
#include "xgEngine.h"
#include "xgSceneGraph.h"

#include "xgEngineDef.h"
#include "xgEngineDef.generated.h"

#include "EditorSceneViewExports.h"
#include "xgUIHostSession.h"
#include <limits>

namespace xg
{
    EditorKernelModule::EditorKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group)
        : ScriptModule(id, moduleID, host, group)
    {}

    EditorKernelModule::~EditorKernelModule()
    {
        Shutdown();
    }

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

        InitUI();
        return true;
    }

    void EditorKernelModule::Shutdown()
    {
        if (!_isValid)
            return;

        ShutdownUI();

        if (_engine && _engine->GetScriptModule(EditorModuleId))
            _engine->RemoveScriptModule(EditorModuleId);
        SetSceneViewRenderer(nullptr);

        _engine = nullptr;
        _isValid = false;
    }

    void EditorKernelModule::Update(float dt)
    {
        if (_uiHost)
            _uiHost->Frame(dt);
    }

    SceneGraph* EditorKernelModule::GetSceneGraph()
    {
        return _engine->GetSubsystem<SceneGraph>(this);
    }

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

        SetSceneViewRenderer(engine->Renderer.valid() ? engine->Renderer.get() : nullptr);
    }

    void EditorKernelModule::ShutdownUI()
    {
        if (!_uiHost)
            return;

        _uiHost->Stop();
        _uiHost.reset();
    }

    void EditorKernelModule::OnMessage(const ScriptMessage&)
    {
    }
}

extern "C"
XG_MODULE_EXPORT xg::ScriptModule* XG_CreateScriptModule(const char* id, int moduleID, xg::ScriptHost* host, const char* group)
{
    if (host && host->GetEngine())
        xg::SetLogger(host->GetEngine()->GetLogger());
    xg::SetLogModule(id);
    return new xg::EditorKernelModule(id, moduleID, host, group);
}
