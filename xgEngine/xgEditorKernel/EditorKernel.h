// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgScriptModule.h"
#include "xgPointers.h"

namespace xg
{
    class ScriptEngine;
    class UIHostSession;

    class EditorKernelModule : public ScriptModule
    {
        // Id of the managed editor module in gameconfig.json "ScriptModules"; removed before the UI host shuts down.
        static constexpr const char* EditorModuleId = "editor";

    public:
        EditorKernelModule(const char* id, int moduleID, ScriptHost* host, const char* group);
        ~EditorKernelModule() override;

        bool Init(ScriptEngine* engine) override;
        void Update(float dt) override;
        void Shutdown() override;

        bool IsValid() const override { return _isValid; }

        SceneGraph* GetSceneGraph() override;

    private:
        void InitUI();
        void ShutdownUI();

        void OnMessage(const ScriptMessage& msg) override;

        ScriptEngine* _engine = nullptr;

        bool _isValid = true;
        bool _editorShell = true;
        bool _multiViewport = true;
        bool _standalone = false;

        xgUniquePtr<UIHostSession> _uiHost;
    };
}
