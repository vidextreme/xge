// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "UIDocument.h"

namespace xg::ui
{
    // View ids of lists that aren't a render view's: a World document, and a render texture.
    constexpr uint64_t WorldTarget = 1ull << 63;
    constexpr uint64_t TextureTarget = 1ull << 62;

    UIRenderList ListOf(const DrawTarget& target);

    class UISystemImpl final : public UISystem, public DocumentHost
    {
        XG_DECLARE_SUBSYSTEM(UISystemImpl, UISystem)
    public:
        UISystemImpl(ResourceSystem* resources, uint32_t moduleId);
        ~UISystemImpl() override;

        void Shutdown() override;

        uint32_t CreateDocument(uint32_t moduleId, const UIDocumentDesc* desc) override;
        bool SetDocument(uint32_t document, const UIDocumentDesc* desc) override;
        void DestroyDocument(uint32_t document) override;
        void ReleaseModule(uint32_t moduleId) override;

        uint32_t CreateElement(uint32_t document, uint32_t parent, UIElementType type, uint32_t index) override;
        void DestroyElement(uint32_t document, uint32_t element) override;
        bool MoveElement(uint32_t document, uint32_t element, uint32_t parent, uint32_t index) override;

        void SetValue(uint32_t document, uint32_t element, UIState state, UIProperty property, const float* value) override;
        void SetText(uint32_t document, uint32_t element, UIState state, UIProperty property, const char* text) override;
        void ClearValue(uint32_t document, uint32_t element, UIState state, UIProperty property) override;
        bool GetValue(uint32_t document, uint32_t element, UIProperty property, float* value) const override;
        uint32_t GetText(uint32_t document, uint32_t element, UIProperty property, char* text, uint32_t capacity) const override;
        void SetCustomState(uint32_t document, uint32_t element, UIState state, bool on) override;
        void SetShownState(uint32_t document, uint32_t element, UIState state) override;

        uint32_t CreateStyle(uint32_t moduleId) override;
        void DestroyStyle(uint32_t style) override;
        void ClearStyle(uint32_t style) override;
        void SetStyleValue(uint32_t style, UIState state, UIProperty property, const float* value) override;
        void SetStyleText(uint32_t style, UIState state, UIProperty property, const char* text) override;
        void SetStyleTransition(uint32_t style, UIState state, float seconds, float delay, int32_t ease) override;
        void SetElementStyle(uint32_t document, uint32_t element, uint32_t style) override;

        void Animate(uint32_t document, uint32_t element, UIProperty property, const float* to, float seconds, float delay, int32_t ease, bool hold) override;
        void ShowValue(uint32_t document, uint32_t element, UIProperty property, const float* value) override;
        bool GetRestValue(uint32_t document, uint32_t element, UIProperty property, float* value) override;
        void StopAnimation(uint32_t document, uint32_t element, UIProperty property) override;

        bool GetElementInfo(uint32_t document, uint32_t element, UIElementInfo* info) override;
        bool GetDocumentSize(uint32_t document, float* width, float* height, float* scale) override;
        uint32_t HitTest(uint32_t document, float x, float y, bool blocking) override;

        void SendPointer(uint32_t document, const UIPointer* pointer) override;
        void SendCommand(uint32_t document, UICommand command) override;
        void SendText(uint32_t document, const char* text) override;
        void SetFocus(uint32_t document, uint32_t element) override;
        void ScrollTo(uint32_t document, uint32_t element, float x, float y) override;

        uint32_t TakeEvents(uint32_t moduleId, UIEvent* events, uint32_t capacity) override;
        void GetStatus(UIStatus* status) const override;
        uint32_t GetDocuments(uint32_t* documents, uint32_t capacity) const override;

        void SetReferenceSize(float width, float height) override;
        void SetFallbackFonts(const ResourceGUID* fonts, uint32_t count) override;
        void SetDefaultTheme(const ResourceGUID* theme) override { _defaultTheme = theme ? *theme : ResourceGUID{}; }
        void GetDefaultTheme(ResourceGUID* theme) const override { *theme = _defaultTheme; }
        void SetUserScale(float scale) override;
        float GetUserScale() const override { return _userScale; }
        void SetSafeArea(const float* insets) override;
        void SetCursorMode(UICursorMode mode) override { _cursorWish = mode; }
        void SetReduceMotion(bool on) override { _reduceMotion = on; }

        void SetGameViewRect(uint64_t view, float x, float y, float width, float height) override;
        void SetInputActive(bool active) override;

        void UpdateInput(InputSystem* input, Window* window, const xgEvent* events, int32_t eventCount, float dt) override;
        void Update(Renderer* renderer, float dt, float gameDt) override;
        void DetachRenderer() override;

        void SetSurface(uint32_t document, const UISurfaceDesc* surface) override;
        uint32_t SetArea(uint32_t moduleId, uint32_t area, const UIAreaDesc* desc) override;
        void SetPointerSource(UIPointerSource source, const float* origin, const float* direction, bool pressed) override;
        bool Raycast(const float* origin, const float* direction, float maxDistance, UIRayHit* hit) override;
        void SetSceneQuery(UISceneQuery* query) override { _scene = query; }

        void InvalidateAsset(const ResourceGUID* asset) override;

    private:
        struct PointerContext
        {
            uint32_t HoverDocument = 0;
            uint32_t PressDocument = 0;
            uint32_t PressElement = 0;
            uint32_t Buttons = 0;
        };

        struct Image
        {
            ResourceHandle Handle = 0;
            ImageRef Ref;
            bool Ready = false;
        };

        struct View
        {
            uint64_t Id = 0;
            float Width = 0.0f;
            float Height = 0.0f;
            DrawTarget Target;
            bool Drawn = false;
            bool Changed = false;
        };

        struct Sent
        {
            uint64_t Id = 0;
            int32_t Width = 0;
            int32_t Height = 0;
        };

        struct Rect
        {
            uint64_t View = 0;
            float X = 0.0f;
            float Y = 0.0f;
            float Width = 0.0f;
            float Height = 0.0f;
        };

        struct Area
        {
            uint32_t Id = 0;
            uint32_t Module = 0;
            UIAreaDesc Desc = {};
            std::vector<float> Vertices;
            std::vector<uint32_t> Indices;
        };

        // Where a ray meets a document, in pixels of its view.
        struct SurfaceHit
        {
            Document* On = nullptr;
            float X = 0.0f;
            float Y = 0.0f;
            float Distance = 0.0f;
            uint64_t Actor = 0;
        };

        struct Placed
        {
            uint32_t Document = 0;
            UISurfacePlace Place = {};
        };

        TextSystem& Fonts() override { return _text; }
        const Style* FindStyle(uint32_t id) const override;
        ImageRef FindImage(const std::string& asset) override;
        void Send(uint32_t module, const UIEvent& event) override;
        UIDevice Device() const override { return _device; }
        bool ReduceMotion() const override { return _reduceMotion; }

        Document* FindDocument(uint32_t id) const;
        Element* FindElement(uint32_t document, uint32_t element, Document** owner = nullptr) const;
        // From the top one down.
        std::vector<Document*> Sorted() const;
        // Those over the screen that take input, and after them those in the scene.
        std::vector<Document*> InputDocuments(bool scene) const;
        static UISurfacePlace PlaceOf(const Document& document);
        // open: also where the document isn't, for a press that is held.
        static bool MeetWorld(const Document& document, const float* origin, const float* direction, bool open, SurfaceHit& hit);
        static bool MeetArea(const Area& area, const float* origin, const float* direction, bool open, float& u, float& v, float& distance);
        // Nearest first.
        std::vector<SurfaceHit> Meet(const float* origin, const float* direction, uint32_t only = 0) const;
        bool PointerRay(float x, float y, float* origin, float* direction) const;
        bool PointScene(float x, float y, float wheelX, float wheelY, uint32_t buttons, bool inside, bool extend);
        // The list a document is drawn into; 0 is the Game view.
        uint64_t TargetOf(const Document& document);
        void SendSurfaces(Renderer& renderer);
        Document* FocusDocument(bool forBack) const;
        bool Point(PointerContext& context, const std::vector<Document*>& documents, float x, float y, float wheelX, float wheelY, uint32_t buttons, bool inside,
            bool extend);
        bool Send(UICommand command);
        void SetDevice(UIDevice device);
        void PollImages();
        void ReleaseImages();
        void SubmitTo(Renderer& renderer, const View& view, uint64_t id, float width, float height);
        View& ViewOf(uint64_t id);

        ResourceSystem* _resources;
        uint32_t _moduleId;
        TextSystem _text;
        std::vector<std::unique_ptr<Document>> _documents;
        std::unordered_map<uint32_t, Style> _styles;
        std::unordered_map<uint32_t, std::vector<UIEvent>> _events;
        std::unordered_map<std::string, Image> _images;
        uint64_t _imagesVersion = 0;
        uint32_t _imageSweep = 0;
        uint32_t _nextId = 0;
        Renderer* _renderer = nullptr;
        std::vector<std::unique_ptr<View>> _views;
        std::vector<Sent> _sent;
        std::vector<Rect> _rects;
        uint32_t _atlasVersion = 0;
        bool _order = true;
        float _reference[2] = { 1920.0f, 1080.0f };
        ResourceGUID _defaultTheme = {};
        float _userScale = 1.0f;
        float _safe[4] = {};
        bool _reduceMotion = false;
        bool _inputActive = true;
        UICursorMode _cursorWish = UICursorMode::Normal;
        UICursorMode _cursor = UICursorMode::Normal;
        UIDevice _device = UIDevice::Mouse;
        PointerContext _pointer;
        PointerContext _scenePointer;
        UISceneQuery* _scene = nullptr;
        UIPointerSource _pointerSource = UIPointerSource::Mouse;
        float _rayOrigin[3] = {};
        float _rayDirection[3] = {};
        bool _rayPressed = false;
        std::vector<Area> _areas;
        std::vector<Placed> _placed;
        std::vector<uint64_t> _sentTextures;
        std::unordered_map<uint32_t, PointerContext> _sentPointers;
        float _mouse[2] = {};
        bool _hasMouse = false;
        uint32_t _mouseButtons = 0;
        // Pressed while over the UI: the game doesn't get them until they are released.
        uint32_t _takenButtons = 0;
        bool _pointerOver = false;
        bool _typing = false;
        bool _shift = false;
        bool _control = false;
        float _stick[2] = {};
        UICommand _held = UICommand::None;
        bool _heldByStick = false;
        float _repeat = 0.0f;
        float _layoutMs = 0.0f;
        float _drawMs = 0.0f;
        uint64_t _primary = 0;
        float _primarySize[2] = {};
    };
}
