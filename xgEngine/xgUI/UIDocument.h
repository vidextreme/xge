// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "UIText.h"
#include "xgRenderer.h"
#include "xgUI.h"
#include "xgUIRender.h"

struct YGNode;
struct YGConfig;

namespace xg::ui
{
    constexpr uint32_t PropertyCount = static_cast<uint32_t>(UIProperty::Count);
    constexpr uint32_t StateCount = static_cast<uint32_t>(UIState::Count);

    constexpr uint32_t StateBit(UIState state) { return 1u << static_cast<uint32_t>(state); }

    enum class TextSlot : uint32_t { Text = 0, TextKey, Placeholder, Font, Image, Control, Mask, Count };

    // Where a property's value is kept: UINoIndex when it isn't of that kind.
    uint32_t ColorSlotOf(UIProperty property);
    uint32_t TextSlotOf(UIProperty property);

    inline bool Has(UIPropertyFlags flags, UIPropertyFlags flag) { return (static_cast<uint32_t>(flags) & static_cast<uint32_t>(flag)) != 0; }
    inline bool Has(UIDocumentFlags flags, UIDocumentFlags flag) { return (static_cast<uint32_t>(flags) & static_cast<uint32_t>(flag)) != 0; }

    // Values given for some states of some properties: an element's own, or a style's.
    struct ValueSet
    {
        struct Number
        {
            UIState State;
            UIProperty Property;
            float Value[4];
        };
        struct String
        {
            UIState State;
            UIProperty Property;
            std::string Value;
        };

        std::vector<Number> Numbers;
        std::vector<String> Strings;

        bool Set(UIState state, UIProperty property, const float* value);
        bool Set(UIState state, UIProperty property, const char* value);
        bool Clear(UIState state, UIProperty property);
        const Number* Find(UIState state, UIProperty property) const;
    };

    struct Transition
    {
        float Seconds = 0.0f;
        float Delay = 0.0f;
        int32_t Ease = 0;
    };

    struct Style
    {
        uint32_t Module = 0;
        ValueSet Values;
        Transition Transitions[StateCount];
    };

    // Every property's value at one moment.
    struct Look
    {
        float Numbers[PropertyCount];
        float Colors[7][4];

        float operator[](UIProperty property) const { return Numbers[static_cast<uint32_t>(property)]; }
        bool On(UIProperty property) const { return Numbers[static_cast<uint32_t>(property)] > 0.5f; }
        int32_t Choice(UIProperty property) const { return static_cast<int32_t>(Numbers[static_cast<uint32_t>(property)] + 0.5f); }
        const float* Color(UIProperty property) const { return Colors[ColorSlotOf(property)]; }
        void Get(UIProperty property, float* value) const;
        void Set(UIProperty property, const float* value);
        bool Same(const Look& other, UIProperty property) const;
    };

    struct Tween
    {
        UIProperty Property;
        // From Animate, not from a state.
        bool FromCode;
        bool Hold;
        bool Done;
        float From[4];
        float To[4];
        float Time;
        float Seconds;
        int32_t Ease;
    };

    struct Element
    {
        uint32_t Id = 0;
        UIElementType Type = UIElementType::Canvas;
        Element* Parent = nullptr;
        std::vector<Element*> Children;

        ValueSet Own;
        uint32_t Style = 0;
        Look Target = {};
        Look Shown = {};
        std::string Texts[static_cast<uint32_t>(TextSlot::Count)];
        uint32_t States = 0;
        uint32_t Custom = 0;
        UIState Forced = UIState::Normal;
        bool Dirty = true;
        bool First = true;
        std::vector<Tween> Tweens;

        YGNode* Node = nullptr;
        // Scroll: the row or column its children are in.
        YGNode* Inner = nullptr;
        // In its parent, before scrolling and transforms.
        float X = 0.0f;
        float Y = 0.0f;
        float W = 0.0f;
        float H = 0.0f;
        float ContentW = 0.0f;
        float ContentH = 0.0f;
        float ScrollX = 0.0f;
        float ScrollY = 0.0f;
        float ScrollToX = 0.0f;
        float ScrollToY = 0.0f;
        int32_t FirstItem = 0;
        int32_t LastItem = -1;

        ShapedText Shaped;
        std::string ShapedFrom;
        TextStyle ShapedStyle;
        uint32_t ShapedVersion = 0;
        std::vector<TextLine> Lines;

        // Its pixels to the view's, as last drawn.
        float World[6] = { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f };
        bool Drawn = false;

        size_t Caret = 0;
        size_t Mark = 0;
        float TextScroll = 0.0f;
        float CaretTime = 0.0f;

        const std::string& Text(TextSlot slot) const { return Texts[static_cast<uint32_t>(slot)]; }
    };

    struct ImageRef
    {
        ResourceHandle Handle = 0;
        uint64_t Texture = 0;
        float Width = 0.0f;
        float Height = 0.0f;
    };

    // What a document needs from the system it is in.
    class DocumentHost
    {
    public:
        virtual ~DocumentHost() = default;
        virtual TextSystem& Fonts() = 0;
        virtual const Style* FindStyle(uint32_t id) const = 0;
        virtual ImageRef FindImage(const std::string& asset) = 0;
        virtual void Send(uint32_t module, const UIEvent& event) = 0;
        virtual UIDevice Device() const = 0;
        virtual bool ReduceMotion() const = 0;
    };

    // The records of one view, filled by its documents from the bottom one up.
    struct DrawTarget
    {
        std::vector<UIPrimitive> Primitives;
        std::vector<UITransform> Transforms;
        std::vector<UIClip> Clips;
        std::vector<uint64_t> Textures;

        void Clear();
        uint32_t TextureIndex(uint64_t id);
    };

    class Document
    {
    public:
        Document(DocumentHost& host, uint32_t id, uint32_t module);
        ~Document();
        Document(const Document&) = delete;
        Document& operator=(const Document&) = delete;

        uint32_t Id() const { return _id; }
        uint32_t Module() const { return _module; }
        UIDocumentDesc Desc = {};
        // World and Texture documents: where they are, once Surface.Size is set.
        UISurfaceDesc Surface = {};
        std::string SurfaceTexture;
        bool OnSurface() const { return Has(UIDocumentFlags::World) || Has(UIDocumentFlags::Texture); }
        bool Has(UIDocumentFlags flag) const { return ui::Has(Desc.Flags, flag); }
        bool Shown() const { return !Has(UIDocumentFlags::Hidden) && _root; }

        Element* Find(uint32_t id) const;
        Element* Root() const { return _root; }
        uint32_t Count() const { return static_cast<uint32_t>(_elements.size()); }
        Element* Create(uint32_t id, Element* parent, UIElementType type, uint32_t index);
        void Destroy(Element* element);
        bool Move(Element* element, Element* parent, uint32_t index);

        void SetValue(Element& element, UIState state, UIProperty property, const float* value);
        void SetText(Element& element, UIState state, UIProperty property, const char* text);
        void ClearValue(Element& element, UIState state, UIProperty property);
        void SetStyle(Element& element, uint32_t style);
        void StyleChanged(uint32_t style);
        void Animate(Element& element, UIProperty property, const float* to, float seconds, float delay, int32_t ease, bool hold);
        void ShowValue(Element& element, UIProperty property, const float* value);
        void StopAnimation(Element& element, UIProperty property);
        void ImageChanged();
        bool Uses(const std::string& image) const;
        void MarkAll();
        void MarkDraw() { _draw = true; }
        void MarkLayout() { _layout = true; }

        // width, height: the view in pixels. insets: the parts of it that are covered.
        void Resize(float width, float height, const float* reference, float userScale, const float* insets);
        void Advance(float dt);
        // States, styles and layout, when something changed.
        void Refresh();
        // Whether it looks different from when it was last drawn.
        bool NeedsDraw() const { return _draw || _layout || _values; }
        void Draw(DrawTarget& target);

        float Scale() const { return _scale; }
        float Width() const { return _width; }
        float Height() const { return _height; }

        bool Enabled(const Element& element) const { return (element.States & StateBit(UIState::Disabled)) == 0; }
        bool Focusable(const Element& element) const;
        static bool IsControl(const Element& element);
        bool IsShown(const Element& element) const;

        // In pixels of the view.
        Element* HitTest(float x, float y, bool blocking) const;
        bool ToLocal(const Element& element, float x, float y, float& localX, float& localY) const;

        void SetHover(Element* element);
        void SetPressed(Element* element);
        void SetFocus(Element* element, bool visible);
        void SetFocusVisible(bool visible);
        Element* Hover() const { return Find(_hover); }
        Element* Pressed() const { return Find(_pressed); }
        Element* Focus() const { return Find(_focus); }
        bool Typing() const;
        void FocusFirst();

        // Mouse, on an element HitTest gave.
        void PointerDown(Element& element, float x, float y, bool extend);
        void PointerHeld(Element& element, float x, float y);
        void PointerUp(Element& element, bool inside);
        bool Wheel(Element* element, float x, float y);
        void ScrollTo(Element& element, float x, float y);
        // False when nothing in it used the command.
        bool Command(UICommand command);
        void Type(std::string_view text);
        // Editing keys of an Input. clipboard is set when text was copied.
        bool Edit(uint32_t key, bool shift, bool control, std::string* clipboard, const char* paste);
        // Shows what the input did.
        void MarkValues() { _values = true; }
        void Info(const Element& element, UIElementInfo& info) const;
        uint32_t PrimitiveCount() const { return _primitives; }

    private:
        struct DrawState
        {
            const float* World;
            float Opacity;
            uint32_t Clip;
            // The size letters are drawn at; the same as World's unless something is growing or shrinking.
            float Size;
            bool Snap;
        };

        // Styles and states.
        void Resolve(Element& element, bool enabled);
        void Compute(const Element& element, uint32_t states, Look& look, std::string* texts) const;
        void Apply(Element& element, uint32_t states);
        void Changed(UIProperty property);
        void AdvanceElement(Element& element, float dt);
        void RemoveTween(Element& element, UIProperty property, bool fromCode);

        // Layout.
        static bool InFlow(const Element& element);
        void Rebuild(Element& element);
        void ApplyLayout(Element& element);
        void LayoutRoot(Element& element, float width, bool fillWidth, float height, bool fillHeight);
        void Arrange(Element& element, float absoluteX, float absoluteY);
        void ArrangeCanvas(Element& element, float absoluteX, float absoluteY);
        void ArrangeStack(Element& element);
        void ArrangeGrid(Element& element);
        void ArrangeScroll(Element& element);
        void ArrangeList(Element& element);
        void Measure(Element& element, float width, float height, float& outWidth, float& outHeight);
        void MeasureGrid(Element& element, float width, float& outWidth, float& outHeight);
        void LayoutInner(Element& element, float width, float height, float& outWidth, float& outHeight);
        void Reshape(Element& element);
        std::string ShownText(const Element& element) const;
        TextStyle StyleOf(const Element& element) const;
        void ClampScroll(Element& element);
        void Release(Element& element);
        static void MarkDirtyLeaves(Element& element);

        // Drawing.
        void DrawElement(Element& element, DrawTarget& target, const DrawState& parent, float x, float y);
        void DrawContent(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform);
        void DrawBox(DrawTarget& target, const DrawState& state, uint32_t transform, float x, float y, float w, float h, const float* fill, float fillOpacity,
            const float* line, float lineWidth, float corner, uint32_t texture, const float* uv, const Look* gradient = nullptr);
        void DrawBack(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform);
        void DrawLines(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform, float x, float y, float width, int32_t align,
            const float* color, float opacity, const std::vector<TextLine>& lines);
        void DrawInput(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform);
        uint32_t PushClip(DrawTarget& target, const DrawState& state, float x, float y, float w, float h, float corner, float soft = 0.0f);
        uint32_t PushMask(DrawTarget& target, const Element& element, const DrawState& state);
        const Element* HitElement(const Element& element, float x, float y, bool blocking) const;

        // Input.
        bool Navigate(UICommand command);
        void Reveal(Element& element);
        void SetNumber(Element& element, float value, bool send);
        void Activate(Element& element);
        void Replace(Element& element, std::string_view text);
        size_t CaretAt(Element& element, float x);
        // An Input's text as one line, with the spaces at its end.
        TextLine InputLine(const Element& element) const;
        // From the element's left edge to the line's; room is what there is for it.
        float InputStart(const Element& element, const TextLine& line, float& left, float& room) const;
        float CaretX(const Element& element, const TextLine& line, const std::vector<TextCluster>& clusters, size_t caret) const;
        void Send(UIEventType type, const Element* element, float value = 0.0f);

        DocumentHost& _host;
        uint32_t _id;
        uint32_t _module;
        Element* _root = nullptr;
        YGConfig* _config = nullptr;
        std::unordered_map<uint32_t, std::unique_ptr<Element>> _elements;
        float _width = 0.0f;
        float _height = 0.0f;
        float _viewWidth = 0.0f;
        float _viewHeight = 0.0f;
        float _scale = 1.0f;
        float _safe[4] = {};
        uint32_t _hover = 0;
        uint32_t _pressed = 0;
        uint32_t _focus = 0;
        bool _focusVisible = false;
        bool _structure = true;
        bool _values = true;
        bool _layout = true;
        bool _draw = true;
        uint32_t _moving = 0;
        uint32_t _primitives = 0;
        uint32_t _fontVersion = 0;
    };
}
