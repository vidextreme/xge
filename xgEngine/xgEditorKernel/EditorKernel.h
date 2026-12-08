// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgScriptModule.h"
#include "xgEvent.h"
#include "xgUIDraw.h"

#include "xgPointers.h"

namespace xg
{
    class ScriptEngine;
    class UIHostSession;
    class NativeTestWindow;
    class NativeFloatingWindow;
    class SceneViewWindow;

    XG_SERIALIZABLE()
        struct PlayerState
    {
        XG_FIELD()
            int health;
        XG_FIELD()
            float x;
        XG_FIELD()
            float y;
    };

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
        // Editor UI lifecycle (xgImUIKit host)
        void InitUI();
        void ShutdownUI();

        void OnMessage(const ScriptMessage& msg) override;
    private:
        ScriptEngine* _engine = nullptr;

        bool _isValid = true;
        bool _editorShell = true;
        bool _multiViewport = true;
        bool _standalone = false;

        xgUniquePtr<UIHostSession> _uiHost;
        xgUniquePtr<NativeTestWindow> _nativeTestWindow;
        xgUniquePtr<NativeFloatingWindow> _nativeFloatingWindow;
        xgUniquePtr<SceneViewWindow> _sceneViewWindows[2];
    };
}
