// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_UI* C ABI for scripts and the editor, over the engine's UISystem. Without one (no game.kernel) every call is harmless.
#include "pch.h"
#include "xgUI.h"
#include "xgScriptEngine.h"

namespace
{
    using namespace xg::ui;

    UISystem* UIOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<UISystem>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT const xg::ui::UIPropertyInfo* XG_UIGetPropertyInfo(uint32_t property)
{
    return xg::ui::GetUIPropertyInfo(property);
}

XG_MODULE_EXPORT void XG_UIGetPropertyDefault(xg::ui::UIElementType type, xg::ui::UIProperty property, float* value)
{
    xg::ui::GetUIPropertyDefault(type, property, value);
}

XG_MODULE_EXPORT uint32_t XG_UICreateDocument(xg::ScriptEngine* engine, uint32_t moduleId, const UIDocumentDesc* desc)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->CreateDocument(moduleId, desc) : 0u;
}

XG_MODULE_EXPORT int32_t XG_UISetDocument(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, const UIDocumentDesc* desc)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? (ui->SetDocument(document, desc) ? 1 : 0) : 0;
}

XG_MODULE_EXPORT void XG_UIDestroyDocument(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->DestroyDocument(document);
}

XG_MODULE_EXPORT uint32_t XG_UICreateElement(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t parent, UIElementType type, uint32_t index)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->CreateElement(document, parent, type, index) : 0u;
}

XG_MODULE_EXPORT void XG_UIDestroyElement(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->DestroyElement(document, element);
}

XG_MODULE_EXPORT int32_t XG_UIMoveElement(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, uint32_t parent, uint32_t index)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? (ui->MoveElement(document, element, parent, index) ? 1 : 0) : 0;
}

XG_MODULE_EXPORT void XG_UISetValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIState state, UIProperty property, const float* value)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetValue(document, element, state, property, value);
}

XG_MODULE_EXPORT void XG_UISetText(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIState state, UIProperty property, const char* text)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetText(document, element, state, property, text);
}

XG_MODULE_EXPORT void XG_UIClearValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIState state, UIProperty property)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->ClearValue(document, element, state, property);
}

XG_MODULE_EXPORT int32_t XG_UIGetValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property, float* value)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? (ui->GetValue(document, element, property, value) ? 1 : 0) : 0;
}

XG_MODULE_EXPORT uint32_t XG_UIGetText(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property, char* text, uint32_t capacity)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->GetText(document, element, property, text, capacity) : 0u;
}

XG_MODULE_EXPORT void XG_UISetCustomState(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIState state, int32_t on)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetCustomState(document, element, state, on != 0);
}

XG_MODULE_EXPORT void XG_UISetShownState(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIState state)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetShownState(document, element, state);
}

XG_MODULE_EXPORT uint32_t XG_UICreateStyle(xg::ScriptEngine* engine, uint32_t moduleId)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->CreateStyle(moduleId) : 0u;
}

XG_MODULE_EXPORT void XG_UIDestroyStyle(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t style)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->DestroyStyle(style);
}

XG_MODULE_EXPORT void XG_UIClearStyle(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t style)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->ClearStyle(style);
}

XG_MODULE_EXPORT void XG_UISetStyleValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t style, UIState state, UIProperty property, const float* value)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetStyleValue(style, state, property, value);
}

XG_MODULE_EXPORT void XG_UISetStyleText(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t style, UIState state, UIProperty property, const char* text)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetStyleText(style, state, property, text);
}

XG_MODULE_EXPORT void XG_UISetStyleTransition(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t style, UIState state, float seconds, float delay, int32_t ease)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetStyleTransition(style, state, seconds, delay, ease);
}

XG_MODULE_EXPORT void XG_UISetElementStyle(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, uint32_t style)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetElementStyle(document, element, style);
}

XG_MODULE_EXPORT void XG_UIAnimate(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property, const float* to, float seconds, float delay, int32_t ease, int32_t hold)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->Animate(document, element, property, to, seconds, delay, ease, hold != 0);
}

XG_MODULE_EXPORT void XG_UIShowValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property, const float* value)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->ShowValue(document, element, property, value);
}

XG_MODULE_EXPORT int32_t XG_UIGetRestValue(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property, float* value)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui && ui->GetRestValue(document, element, property, value) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_UIStopAnimation(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIProperty property)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->StopAnimation(document, element, property);
}

XG_MODULE_EXPORT int32_t XG_UIGetElementInfo(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, UIElementInfo* info)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? (ui->GetElementInfo(document, element, info) ? 1 : 0) : 0;
}

XG_MODULE_EXPORT int32_t XG_UIGetDocumentSize(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, float* width, float* height, float* scale)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? (ui->GetDocumentSize(document, width, height, scale) ? 1 : 0) : 0;
}

XG_MODULE_EXPORT uint32_t XG_UIHitTest(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, float x, float y, int32_t blocking)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->HitTest(document, x, y, blocking != 0) : 0u;
}

XG_MODULE_EXPORT void XG_UISendPointer(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, const UIPointer* pointer)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SendPointer(document, pointer);
}

XG_MODULE_EXPORT void XG_UISendCommand(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, UICommand command)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SendCommand(document, command);
}

XG_MODULE_EXPORT void XG_UISendText(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, const char* text)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SendText(document, text);
}

XG_MODULE_EXPORT void XG_UISetFocus(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetFocus(document, element);
}

XG_MODULE_EXPORT void XG_UIScrollTo(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, uint32_t element, float x, float y)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->ScrollTo(document, element, x, y);
}

XG_MODULE_EXPORT uint32_t XG_UITakeEvents(xg::ScriptEngine* engine, uint32_t moduleId, UIEvent* events, uint32_t capacity)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->TakeEvents(moduleId, events, capacity) : 0u;
}

XG_MODULE_EXPORT void XG_UIGetStatus(xg::ScriptEngine* engine, uint32_t moduleId, UIStatus* status)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->GetStatus(status);
}

XG_MODULE_EXPORT uint32_t XG_UIGetDocuments(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t* documents, uint32_t capacity)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->GetDocuments(documents, capacity) : 0u;
}

XG_MODULE_EXPORT void XG_UISetReferenceSize(xg::ScriptEngine* engine, uint32_t moduleId, float width, float height)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetReferenceSize(width, height);
}

XG_MODULE_EXPORT void XG_UISetFallbackFonts(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* fonts, uint32_t count)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetFallbackFonts(fonts, count);
}

XG_MODULE_EXPORT void XG_UIGetDefaultTheme(xg::ScriptEngine* engine, uint32_t moduleId, xg::ResourceGUID* theme)
{
    *theme = {};
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->GetDefaultTheme(theme);
}

XG_MODULE_EXPORT void XG_UISetUserScale(xg::ScriptEngine* engine, uint32_t moduleId, float scale)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetUserScale(scale);
}

XG_MODULE_EXPORT float XG_UIGetUserScale(xg::ScriptEngine* engine, uint32_t moduleId)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->GetUserScale() : 1.0f;
}

XG_MODULE_EXPORT void XG_UISetSafeArea(xg::ScriptEngine* engine, uint32_t moduleId, const float* insets)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetSafeArea(insets);
}

XG_MODULE_EXPORT void XG_UISetCursorMode(xg::ScriptEngine* engine, uint32_t moduleId, UICursorMode mode)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetCursorMode(mode);
}

XG_MODULE_EXPORT void XG_UISetReduceMotion(xg::ScriptEngine* engine, uint32_t moduleId, int32_t on)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetReduceMotion(on != 0);
}

XG_MODULE_EXPORT void XG_UISetGameViewRect(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t view, float x, float y, float width, float height)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetGameViewRect(view, x, y, width, height);
}

XG_MODULE_EXPORT void XG_UISetInputActive(xg::ScriptEngine* engine, uint32_t moduleId, int32_t active)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetInputActive(active != 0);
}

XG_MODULE_EXPORT void XG_UIInvalidateAsset(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->InvalidateAsset(asset);
}

XG_MODULE_EXPORT void XG_UISetSurface(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t document, const UISurfaceDesc* surface)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetSurface(document, surface);
}

XG_MODULE_EXPORT uint32_t XG_UISetArea(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t area, const UIAreaDesc* desc)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui ? ui->SetArea(moduleId, area, desc) : 0u;
}

XG_MODULE_EXPORT void XG_UISetPointerSource(xg::ScriptEngine* engine, uint32_t moduleId, UIPointerSource source, const float* origin, const float* direction, int32_t pressed)
{
    if (UISystem* ui = UIOf(engine, moduleId))
        ui->SetPointerSource(source, origin, direction, pressed != 0);
}

XG_MODULE_EXPORT int32_t XG_UIRaycast(xg::ScriptEngine* engine, uint32_t moduleId, const float* origin, const float* direction, float maxDistance, UIRayHit* hit)
{
    UISystem* ui = UIOf(engine, moduleId);
    return ui && origin && direction && ui->Raycast(origin, direction, maxDistance, hit) ? 1 : 0;
}
