# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgScriptNative.vcxproj.
xge_target(xgScriptNative SHARED
    SOURCES pch.cpp InteropSubsystem.cpp interop/xgLogInterop.cpp interop/xgProjectInterop.cpp interop/xgResourceInterop.cpp interop/xgRenderInterop.cpp interop/xgComponentDataInterop.cpp interop/xgFrameTimingsInterop.cpp interop/xgDispatchInterop.cpp interop/xgJobInterop.cpp
            interop/xgUIHostInterop.cpp interop/xgMat4x4Interop.cpp interop/xgQuatInterop.cpp
            interop/xgScriptMessageInterop.cpp interop/xgVec2Interop.cpp interop/xgVec3Interop.cpp
            interop/xgGeometryInterop.cpp interop/xgMathExtInterop.cpp interop/xgPhysicsInterop.cpp interop/xgNavigationInterop.cpp interop/xgAudioInterop.cpp interop/xgInputInterop.cpp NativeSubsystem.cpp ScriptModuleNative.cpp ScriptModuleFunctions.cpp ScriptHostNative.cpp ScriptNative.cpp
            interop/xgGeometryInterop.cpp interop/xgMathExtInterop.cpp interop/xgPhysicsInterop.cpp interop/xgNavigationInterop.cpp interop/xgUIInterop.cpp interop/xgInputInterop.cpp NativeSubsystem.cpp ScriptModuleNative.cpp ScriptModuleFunctions.cpp ScriptHostNative.cpp ScriptNative.cpp
    INCLUDES ${XGE_ROOT}/xgCore/public public ${XGE_ROOT}/xgCore/Generated ${XGE_ROOT}/xgEditorKit/public
             ${XGE_ROOT}/xgImUIKit/public
    LINKS xgBase xgEditorKit xgImUIKit xgPlatform)
