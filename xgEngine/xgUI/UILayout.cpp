// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIDocument.h"
#include <yoga/Yoga.h>

namespace xg::ui
{
    namespace
    {
        constexpr float Free = YGUndefined;
        // How wide a letterless control is when nothing says so.
        constexpr float BarWidth = 200.0f;

        bool IsFree(float value) { return std::isnan(value); }

        YGAlign AlignOf(int32_t align)
        {
            switch (static_cast<UIAlign>(align))
            {
            case UIAlign::Center: return YGAlignCenter;
            case UIAlign::End: return YGAlignFlexEnd;
            case UIAlign::Stretch: return YGAlignStretch;
            default: return YGAlignFlexStart;
            }
        }

        struct NodeContext
        {
            Document* Owner;
            Element* Item;
        };

        float Limit(float value, float least, float most)
        {
            if (most > 0.0f)
                value = (std::min)(value, most);
            return (std::max)(value, least);
        }
    }

    Document::Document(DocumentHost& host, uint32_t id, uint32_t module) : _host(host), _id(id), _module(module)
    {
        _config = YGConfigNew();
        YGConfigSetPointScaleFactor(_config, 0.0f);
        YGConfigSetUseWebDefaults(_config, false);
    }

    Document::~Document()
    {
        if (_root)
            Destroy(_root);
        YGConfigFree(_config);
    }

    Element* Document::Find(uint32_t id) const
    {
        const auto found = id == 0 ? _elements.end() : _elements.find(id);
        return found != _elements.end() ? found->second.get() : nullptr;
    }

    Element* Document::Create(uint32_t id, Element* parent, UIElementType type, uint32_t index)
    {
        if (!parent && _root)
            Destroy(_root);
        auto created = std::make_unique<Element>();
        Element* element = created.get();
        element->Id = id;
        element->Type = type;
        element->Parent = parent;
        element->Node = YGNodeNewWithConfig(_config);
        YGNodeSetContext(element->Node, new NodeContext{ this, element });
        if (type == UIElementType::Scroll)
            element->Inner = YGNodeNewWithConfig(_config);
        _elements.emplace(id, std::move(created));
        if (parent)
            parent->Children.insert(parent->Children.begin() + (std::min)(static_cast<size_t>(index), parent->Children.size()), element);
        else
            _root = element;
        _structure = true;
        _values = true;
        _layout = true;
        return element;
    }

    void Document::Release(Element& element)
    {
        for (Element* child : element.Children)
            Release(*child);
        if (_hover == element.Id)
            _hover = 0;
        if (_pressed == element.Id)
            _pressed = 0;
        if (_focus == element.Id)
            _focus = 0;
        YGNodeRef owner = YGNodeGetParent(element.Node);
        if (owner)
            YGNodeRemoveChild(owner, element.Node);
        YGNodeRemoveAllChildren(element.Node);
        delete static_cast<NodeContext*>(YGNodeGetContext(element.Node));
        YGNodeFree(element.Node);
        if (element.Inner)
        {
            YGNodeRemoveAllChildren(element.Inner);
            YGNodeFree(element.Inner);
        }
        _elements.erase(element.Id);
    }

    void Document::Destroy(Element* element)
    {
        if (Element* parent = element->Parent)
            std::erase(parent->Children, element);
        if (element == _root)
            _root = nullptr;
        Release(*element);
        _structure = true;
        _layout = true;
        _draw = true;
    }

    bool Document::Move(Element* element, Element* parent, uint32_t index)
    {
        if (!parent || element == _root)
            return false;
        for (const Element* at = parent; at; at = at->Parent)
            if (at == element)
                return false;
        std::erase(element->Parent->Children, element);
        element->Parent = parent;
        parent->Children.insert(parent->Children.begin() + (std::min)(static_cast<size_t>(index), parent->Children.size()), element);
        _structure = true;
        _layout = true;
        _draw = true;
        return true;
    }

    bool Document::InFlow(const Element& element)
    {
        return element.Type == UIElementType::Row || element.Type == UIElementType::Column
            || (element.Type == UIElementType::Button && !element.Children.empty());
    }

    void Document::Rebuild(Element& element)
    {
        YGNodeRemoveAllChildren(element.Node);
        if (element.Inner)
            YGNodeRemoveAllChildren(element.Inner);
        for (Element* child : element.Children)
            Rebuild(*child);
    }

    void Document::MarkDirtyLeaves(Element& element)
    {
        for (Element* child : element.Children)
            MarkDirtyLeaves(*child);
        if (!InFlow(element) && YGNodeHasMeasureFunc(element.Node))
            YGNodeMarkDirty(element.Node);
    }

    TextStyle Document::StyleOf(const Element& element) const
    {
        const Look& look = element.Shown;
        TextStyle style;
        style.Font = _host.Fonts().FindFont(element.Text(TextSlot::Font));
        style.Size = (std::max)(look[UIProperty::FontSize], 1.0f);
        style.Spacing = look[UIProperty::LetterSpacing];
        style.LineHeight = look[UIProperty::LineHeight];
        style.Bold = look.On(UIProperty::Bold);
        style.RightToLeft = Has(UIDocumentFlags::RightToLeft);
        return style;
    }

    std::string Document::ShownText(const Element& element) const
    {
        const std::string& text = element.Text(TextSlot::Text);
        if (element.Type == UIElementType::Input)
        {
            if (!element.Shown.On(UIProperty::Password))
                return text;
            std::string dots;
            for (size_t at = 0; at < text.size();)
            {
                NextCharacter(text, at);
                dots += "\xE2\x80\xA2";
            }
            return dots;
        }
        if (element.Type != UIElementType::InputIcon || !text.empty())
            return text;
        const std::string& control = element.Text(TextSlot::Control);
        const bool pad = _host.Device() == UIDevice::Gamepad;
        if (control == "Submit")
            return pad ? "A" : "Enter";
        if (control == "Back")
            return pad ? "B" : "Esc";
        return control;
    }

    void Document::Reshape(Element& element)
    {
        const std::string text = ShownText(element);
        const TextStyle style = StyleOf(element);
        const uint32_t version = _host.Fonts().Version();
        if (element.ShapedVersion == version && element.ShapedFrom == text && element.ShapedStyle == style)
            return;
        const bool same = element.ShapedVersion == version && element.ShapedFrom == text && element.ShapedStyle.Font == style.Font
            && element.ShapedStyle.Bold == style.Bold && element.ShapedStyle.RightToLeft == style.RightToLeft
            && (element.ShapedStyle.Spacing != 0.0f) == (style.Spacing != 0.0f);
        if (!same)
            _host.Fonts().Shape(text, style, element.Shaped);
        element.ShapedVersion = version;
        element.ShapedFrom = text;
        element.ShapedStyle = style;
        if (YGNodeHasMeasureFunc(element.Node))
            YGNodeMarkDirty(element.Node);
    }

    void Document::ApplyLayout(Element& element)
    {
        const Look& look = element.Shown;
        YGNodeRef node = element.Node;
        YGNodeStyleSetDisplay(node, look.On(UIProperty::Visible) ? YGDisplayFlex : YGDisplayNone);
        if (!look.On(UIProperty::Visible))
            return;

        const Element* parent = element.Parent;
        const bool flow = parent && (InFlow(*parent) || parent->Type == UIElementType::Scroll);
        if (flow)
        {
            const bool sideways = parent->Type == UIElementType::Row || parent->Type == UIElementType::Button
                || (parent->Type == UIElementType::Scroll && parent->Shown.Choice(UIProperty::Direction) == static_cast<int32_t>(UIDirection::Horizontal));
            const UISize widthMode = static_cast<UISize>(look.Choice(UIProperty::WidthMode));
            const UISize heightMode = static_cast<UISize>(look.Choice(UIProperty::HeightMode));
            const UISize mainMode = sideways ? widthMode : heightMode;
            const UISize crossMode = sideways ? heightMode : widthMode;
            if (widthMode == UISize::Fixed)
                YGNodeStyleSetWidth(node, look[UIProperty::Width]);
            else
                YGNodeStyleSetWidthAuto(node);
            if (heightMode == UISize::Fixed)
                YGNodeStyleSetHeight(node, look[UIProperty::Height]);
            else
                YGNodeStyleSetHeightAuto(node);
            const float most[2] = { look[UIProperty::MaxWidth], look[UIProperty::MaxHeight] };
            YGNodeStyleSetMinWidth(node, look[UIProperty::MinWidth] > 0.0f ? look[UIProperty::MinWidth] : Free);
            YGNodeStyleSetMinHeight(node, look[UIProperty::MinHeight] > 0.0f ? look[UIProperty::MinHeight] : Free);
            YGNodeStyleSetMaxWidth(node, most[0] > 0.0f ? most[0] : Free);
            YGNodeStyleSetMaxHeight(node, most[1] > 0.0f ? most[1] : Free);
            const bool text = element.Type == UIElementType::Text && look.On(UIProperty::WrapText);
            YGNodeStyleSetFlexGrow(node, mainMode == UISize::Fill ? (std::max)(look[UIProperty::Grow], 0.0f) : 0.0f);
            YGNodeStyleSetFlexShrink(node, mainMode == UISize::Fill || (text && mainMode == UISize::Fit) ? 1.0f : 0.0f);
            const UISize parentMain = static_cast<UISize>(parent->Shown.Choice(sideways ? UIProperty::WidthMode : UIProperty::HeightMode));
            if (mainMode == UISize::Fill && parentMain != UISize::Fit && parent->Type != UIElementType::Scroll)
                YGNodeStyleSetFlexBasis(node, 0.0f);
            else
                YGNodeStyleSetFlexBasisAuto(node);
            const int32_t self = look.Choice(UIProperty::AlignSelf);
            YGNodeStyleSetAlignSelf(node, crossMode == UISize::Fill ? YGAlignStretch : self > 0 ? AlignOf(self - 1) : YGAlignAuto);
        }

        const bool pads = element.Type != UIElementType::Image && element.Type != UIElementType::Progress && element.Type != UIElementType::Slider;
        YGNodeStyleSetPadding(node, YGEdgeStart, pads ? look[UIProperty::PaddingStart] : 0.0f);
        YGNodeStyleSetPadding(node, YGEdgeTop, pads ? look[UIProperty::PaddingTop] : 0.0f);
        YGNodeStyleSetPadding(node, YGEdgeEnd, pads ? look[UIProperty::PaddingEnd] : 0.0f);
        YGNodeStyleSetPadding(node, YGEdgeBottom, pads ? look[UIProperty::PaddingBottom] : 0.0f);

        YGNodeRef container = InFlow(element) ? node : element.Inner;
        if (container)
        {
            const bool button = element.Type == UIElementType::Button;
            const bool sideways = element.Type == UIElementType::Row || button
                || (element.Inner && look.Choice(UIProperty::Direction) == static_cast<int32_t>(UIDirection::Horizontal));
            YGNodeStyleSetFlexDirection(container, sideways ? YGFlexDirectionRow : YGFlexDirectionColumn);
            YGNodeStyleSetAlignItems(container, AlignOf(look.Choice(UIProperty::Align)));
            const int32_t justify = button ? static_cast<int32_t>(UIJustify::Center) : element.Inner ? 0 : look.Choice(UIProperty::Justify);
            YGNodeStyleSetJustifyContent(container, justify == 1 ? YGJustifyCenter : justify == 2 ? YGJustifyFlexEnd : justify == 3 ? YGJustifySpaceBetween : YGJustifyFlexStart);
            YGNodeStyleSetFlexWrap(container, !button && !element.Inner && look.On(UIProperty::Wrap) ? YGWrapWrap : YGWrapNoWrap);
            YGNodeStyleSetGap(container, YGGutterAll, look[UIProperty::Gap]);
            if (YGNodeGetChildCount(container) == 0)
            {
                YGNodeSetMeasureFunc(container, nullptr);
                for (size_t i = 0; i < element.Children.size(); ++i)
                    YGNodeInsertChild(container, element.Children[i]->Node, i);
            }
        }
        if (container != node && !YGNodeHasMeasureFunc(node))
        {
            YGNodeSetMeasureFunc(node, [](YGNodeConstRef at, float width, YGMeasureMode widthMode, float height, YGMeasureMode heightMode) -> YGSize
            {
                const auto* context = static_cast<const NodeContext*>(YGNodeGetContext(at));
                YGSize size = {};
                context->Owner->Measure(*context->Item, widthMode == YGMeasureModeUndefined ? Free : width, heightMode == YGMeasureModeUndefined ? Free : height,
                    size.width, size.height);
                if (widthMode == YGMeasureModeExactly || (widthMode == YGMeasureModeAtMost && size.width > width))
                    size.width = width;
                if (heightMode == YGMeasureModeExactly || (heightMode == YGMeasureModeAtMost && size.height > height))
                    size.height = height;
                return size;
            });
        }
        const bool text = element.Type == UIElementType::Text || element.Type == UIElementType::Button || element.Type == UIElementType::Toggle
            || element.Type == UIElementType::Input || element.Type == UIElementType::InputIcon;
        if (text)
            Reshape(element);
        for (Element* child : element.Children)
            ApplyLayout(*child);
    }

    void Document::LayoutRoot(Element& element, float width, bool fillWidth, float height, bool fillHeight)
    {
        const Look& look = element.Shown;
        YGNodeRef node = element.Node;
        const UISize widthMode = static_cast<UISize>(look.Choice(UIProperty::WidthMode));
        const UISize heightMode = static_cast<UISize>(look.Choice(UIProperty::HeightMode));
        const float mostWidth = look[UIProperty::MaxWidth];
        const float mostHeight = look[UIProperty::MaxHeight];
        const auto limit = [](float available, float most) { return IsFree(available) ? (most > 0.0f ? most : Free) : most > 0.0f ? (std::min)(available, most) : available; };
        YGNodeStyleSetFlexGrow(node, 0.0f);
        YGNodeStyleSetFlexBasisAuto(node);
        if ((fillWidth || widthMode == UISize::Fill) && !IsFree(width))
            YGNodeStyleSetWidth(node, Limit((std::max)(width, 0.0f), look[UIProperty::MinWidth], mostWidth));
        else if (widthMode == UISize::Fixed)
            YGNodeStyleSetWidth(node, look[UIProperty::Width]);
        else
            YGNodeStyleSetWidthAuto(node);
        if ((fillHeight || heightMode == UISize::Fill) && !IsFree(height))
            YGNodeStyleSetHeight(node, Limit((std::max)(height, 0.0f), look[UIProperty::MinHeight], mostHeight));
        else if (heightMode == UISize::Fixed)
            YGNodeStyleSetHeight(node, look[UIProperty::Height]);
        else
            YGNodeStyleSetHeightAuto(node);
        const bool fits = widthMode == UISize::Fit && !fillWidth;
        YGNodeStyleSetMinWidth(node, look[UIProperty::MinWidth] > 0.0f ? look[UIProperty::MinWidth] : Free);
        YGNodeStyleSetMinHeight(node, look[UIProperty::MinHeight] > 0.0f ? look[UIProperty::MinHeight] : Free);
        YGNodeStyleSetMaxWidth(node, fits ? limit(width, mostWidth) : mostWidth > 0.0f ? mostWidth : Free);
        YGNodeStyleSetMaxHeight(node, mostHeight > 0.0f ? mostHeight : Free);
        YGNodeCalculateLayout(node, Free, Free, Has(UIDocumentFlags::RightToLeft) ? YGDirectionRTL : YGDirectionLTR);
        element.W = YGNodeLayoutGetWidth(node);
        element.H = YGNodeLayoutGetHeight(node);
    }

    void Document::LayoutInner(Element& element, float width, float height, float& outWidth, float& outHeight)
    {
        const Look& look = element.Shown;
        const auto direction = static_cast<UIDirection>(look.Choice(UIProperty::Direction));
        YGNodeRef inner = element.Inner;
        YGNodeStyleSetWidthAuto(inner);
        YGNodeStyleSetHeightAuto(inner);
        YGNodeStyleSetMinWidth(inner, IsFree(width) ? Free : width);
        YGNodeStyleSetMinHeight(inner, IsFree(height) ? Free : height);
        if (direction == UIDirection::Vertical && !IsFree(width))
            YGNodeStyleSetWidth(inner, width);
        if (direction == UIDirection::Horizontal && !IsFree(height))
            YGNodeStyleSetHeight(inner, height);
        YGNodeCalculateLayout(inner, Free, Free, Has(UIDocumentFlags::RightToLeft) ? YGDirectionRTL : YGDirectionLTR);
        outWidth = YGNodeLayoutGetWidth(inner);
        outHeight = YGNodeLayoutGetHeight(inner);
    }

    void Document::MeasureGrid(Element& element, float width, float& outWidth, float& outHeight)
    {
        const Look& look = element.Shown;
        const int32_t columns = (std::max)(look.Choice(UIProperty::Columns), 1);
        const float gap = look[UIProperty::Gap];
        float cell = IsFree(width) ? Free : (std::max)((width - gap * static_cast<float>(columns - 1)) / static_cast<float>(columns), 0.0f);
        if (IsFree(cell))
        {
            float widest = 0.0f;
            for (Element* child : element.Children)
            {
                if (!child->Shown.On(UIProperty::Visible))
                    continue;
                LayoutRoot(*child, Free, false, Free, false);
                widest = (std::max)(widest, child->W);
            }
            cell = widest;
        }
        const bool stretch = look.Choice(UIProperty::Align) == static_cast<int32_t>(UIAlign::Stretch);
        int32_t at = 0;
        float row = 0.0f;
        outHeight = 0.0f;
        for (Element* child : element.Children)
        {
            if (!child->Shown.On(UIProperty::Visible))
                continue;
            if (at == columns)
            {
                outHeight += row + gap;
                row = 0.0f;
                at = 0;
            }
            LayoutRoot(*child, cell, stretch, Free, false);
            row = (std::max)(row, child->H);
            ++at;
        }
        outHeight += row;
        outWidth = cell * static_cast<float>(columns) + gap * static_cast<float>(columns - 1);
    }

    void Document::Measure(Element& element, float width, float height, float& outWidth, float& outHeight)
    {
        const Look& look = element.Shown;
        outWidth = 0.0f;
        outHeight = 0.0f;
        const float line = element.Shaped.Height * element.ShapedStyle.Size;
        switch (element.Type)
        {
        case UIElementType::Canvas:
            for (Element* child : element.Children)
            {
                if (!child->Shown.On(UIProperty::Visible))
                    continue;
                const Look& own = child->Shown;
                const auto x = static_cast<UIAnchor>(own.Choice(UIProperty::AnchorX));
                const auto y = static_cast<UIAnchor>(own.Choice(UIProperty::AnchorY));
                LayoutRoot(*child, width, false, height, false);
                const float left = own[UIProperty::X];
                const float top = own[UIProperty::Y];
                outWidth = (std::max)(outWidth, child->W + (x == UIAnchor::Center ? std::abs(left) * 2.0f : left + (x == UIAnchor::Stretch ? own[UIProperty::EndX] : 0.0f)));
                outHeight = (std::max)(outHeight, child->H + (y == UIAnchor::Center ? std::abs(top) * 2.0f : top + (y == UIAnchor::Stretch ? own[UIProperty::EndY] : 0.0f)));
            }
            break;
        case UIElementType::Stack:
        case UIElementType::Document:
            for (Element* child : element.Children)
            {
                if (!child->Shown.On(UIProperty::Visible))
                    continue;
                LayoutRoot(*child, width, false, height, false);
                outWidth = (std::max)(outWidth, child->W);
                outHeight = (std::max)(outHeight, child->H);
            }
            break;
        case UIElementType::Grid:
            MeasureGrid(element, width, outWidth, outHeight);
            break;
        case UIElementType::Scroll:
            LayoutInner(element, width, Free, outWidth, outHeight);
            break;
        case UIElementType::List:
        {
            const bool sideways = look.Choice(UIProperty::Direction) == static_cast<int32_t>(UIDirection::Horizontal);
            const int32_t columns = (std::max)(look.Choice(UIProperty::Columns), 1);
            const int32_t rows = (look.Choice(UIProperty::ItemCount) + columns - 1) / columns;
            const float length = (std::max)(static_cast<float>(rows) * (look[UIProperty::ItemSize] + look[UIProperty::Gap]) - look[UIProperty::Gap], 0.0f);
            outWidth = sideways ? length : IsFree(width) ? BarWidth : width;
            outHeight = sideways ? (IsFree(height) ? BarWidth : height) : length;
            break;
        }
        case UIElementType::Text:
        {
            std::vector<TextLine> lines;
            const auto most = static_cast<uint32_t>((std::max)(look.Choice(UIProperty::MaxLines), 0));
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, width, look.On(UIProperty::WrapText), most, false, lines);
            for (const TextLine& at : lines)
                outWidth = (std::max)(outWidth, at.Width);
            outHeight = line * element.ShapedStyle.LineHeight * static_cast<float>(lines.size());
            break;
        }
        case UIElementType::Button:
        case UIElementType::InputIcon:
        {
            std::vector<TextLine> lines;
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, -1.0f, false, 0, false, lines);
            for (const TextLine& at : lines)
                outWidth = (std::max)(outWidth, at.Width);
            outHeight = line * static_cast<float>(lines.size());
            if (element.Type == UIElementType::InputIcon)
            {
                outWidth = (std::max)(outWidth + element.ShapedStyle.Size * 0.7f, IsFree(height) ? outHeight : height);
                outHeight = IsFree(height) ? outHeight : height;
            }
            break;
        }
        case UIElementType::Toggle:
        {
            std::vector<TextLine> lines;
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, -1.0f, false, 1, false, lines);
            outHeight = line;
            outWidth = line + (lines[0].Width > 0.0f ? line * 0.4f + lines[0].Width : 0.0f);
            break;
        }
        case UIElementType::Input:
            outWidth = BarWidth;
            outHeight = line;
            break;
        case UIElementType::Image:
        {
            const ImageRef image = _host.FindImage(element.Text(TextSlot::Image));
            outWidth = image.Width;
            outHeight = image.Height;
            if (image.Width > 0.0f && image.Height > 0.0f)
            {
                if (!IsFree(width) && image.Width > width)
                {
                    outWidth = width;
                    outHeight = image.Height * width / image.Width;
                }
                if (!IsFree(height) && outHeight > height)
                {
                    outWidth *= height / outHeight;
                    outHeight = height;
                }
            }
            break;
        }
        case UIElementType::Progress:
        case UIElementType::Slider:
            outWidth = BarWidth;
            outHeight = 20.0f;
            break;
        default:
            break;
        }
    }

    void Document::ArrangeCanvas(Element& element, float absoluteX, float absoluteY)
    {
        const bool mirrored = Has(UIDocumentFlags::RightToLeft);
        for (Element* child : element.Children)
        {
            const Look& look = child->Shown;
            if (!look.On(UIProperty::Visible))
                continue;
            float inset[4] = {};
            if (look.On(UIProperty::SafeArea))
            {
                inset[0] = (std::max)(_safe[0] - absoluteX, 0.0f);
                inset[1] = (std::max)(_safe[1] - absoluteY, 0.0f);
                inset[2] = (std::max)(absoluteX + element.W - (_width - _safe[2]), 0.0f);
                inset[3] = (std::max)(absoluteY + element.H - (_height - _safe[3]), 0.0f);
                if (mirrored)
                    std::swap(inset[0], inset[2]);
            }
            const float width = element.W - inset[0] - inset[2];
            const float height = element.H - inset[1] - inset[3];
            const auto x = static_cast<UIAnchor>(look.Choice(UIProperty::AnchorX));
            const auto y = static_cast<UIAnchor>(look.Choice(UIProperty::AnchorY));
            const float left = look[UIProperty::X];
            const float top = look[UIProperty::Y];
            const float roomX = (std::max)(x == UIAnchor::Stretch ? width - left - look[UIProperty::EndX] : x == UIAnchor::Center ? width : width - left, 0.0f);
            const float roomY = (std::max)(y == UIAnchor::Stretch ? height - top - look[UIProperty::EndY] : y == UIAnchor::Center ? height : height - top, 0.0f);
            LayoutRoot(*child, roomX, x == UIAnchor::Stretch, roomY, y == UIAnchor::Stretch);
            const auto place = [](UIAnchor anchor, float start, float room, float offset, float size)
            {
                return start + (anchor == UIAnchor::Center ? (room - size) * 0.5f + offset : anchor == UIAnchor::End ? room - size - offset : offset);
            };
            child->X = place(x, inset[0], width, left, child->W);
            child->Y = place(y, inset[1], height, top, child->H);
            if (mirrored)
                child->X = element.W - child->X - child->W;
        }
    }

    void Document::ArrangeStack(Element& element)
    {
        const bool mirrored = Has(UIDocumentFlags::RightToLeft);
        const float left = YGNodeLayoutGetPadding(element.Node, YGEdgeLeft);
        const float top = YGNodeLayoutGetPadding(element.Node, YGEdgeTop);
        const float width = (std::max)(element.W - left - YGNodeLayoutGetPadding(element.Node, YGEdgeRight), 0.0f);
        const float height = (std::max)(element.H - top - YGNodeLayoutGetPadding(element.Node, YGEdgeBottom), 0.0f);
        const bool nested = element.Type == UIElementType::Document;
        for (Element* child : element.Children)
        {
            if (!child->Shown.On(UIProperty::Visible))
                continue;
            const int32_t self = child->Shown.Choice(UIProperty::AlignSelf);
            const auto align = nested ? UIAlign::Stretch : static_cast<UIAlign>(self > 0 ? self - 1 : element.Shown.Choice(UIProperty::Align));
            LayoutRoot(*child, width, align == UIAlign::Stretch, height, align == UIAlign::Stretch);
            const float share = align == UIAlign::Center ? 0.5f : align == UIAlign::End ? 1.0f : 0.0f;
            child->X = left + (width - child->W) * (mirrored ? 1.0f - share : share);
            child->Y = top + (height - child->H) * share;
        }
    }

    void Document::ArrangeGrid(Element& element)
    {
        const Look& look = element.Shown;
        const bool mirrored = Has(UIDocumentFlags::RightToLeft);
        const float left = YGNodeLayoutGetPadding(element.Node, YGEdgeLeft);
        const float top = YGNodeLayoutGetPadding(element.Node, YGEdgeTop);
        const float width = (std::max)(element.W - left - YGNodeLayoutGetPadding(element.Node, YGEdgeRight), 0.0f);
        const int32_t columns = (std::max)(look.Choice(UIProperty::Columns), 1);
        const float gap = look[UIProperty::Gap];
        const float cell = (std::max)((width - gap * static_cast<float>(columns - 1)) / static_cast<float>(columns), 0.0f);
        std::vector<Element*> shown;
        for (Element* child : element.Children)
            if (child->Shown.On(UIProperty::Visible))
                shown.push_back(child);
        float y = top;
        for (size_t first = 0; first < shown.size(); first += static_cast<size_t>(columns))
        {
            const size_t end = (std::min)(first + static_cast<size_t>(columns), shown.size());
            const auto alignOf = [&](const Element& child)
            {
                const int32_t self = child.Shown.Choice(UIProperty::AlignSelf);
                return static_cast<UIAlign>(self > 0 ? self - 1 : look.Choice(UIProperty::Align));
            };
            float row = 0.0f;
            for (size_t i = first; i < end; ++i)
            {
                LayoutRoot(*shown[i], cell, alignOf(*shown[i]) == UIAlign::Stretch, Free, false);
                row = (std::max)(row, shown[i]->H);
            }
            for (size_t i = first; i < end; ++i)
            {
                Element& child = *shown[i];
                const UIAlign align = alignOf(child);
                const bool tall = align == UIAlign::Stretch || child.Shown.Choice(UIProperty::HeightMode) == static_cast<int32_t>(UISize::Fill);
                if (tall && child.H != row)
                    LayoutRoot(child, cell, align == UIAlign::Stretch, row, align == UIAlign::Stretch);
                const float share = align == UIAlign::Center ? 0.5f : align == UIAlign::End ? 1.0f : 0.0f;
                child.X = left + static_cast<float>(i - first) * (cell + gap) + (cell - child.W) * share;
                child.Y = y + (row - child.H) * share;
                if (mirrored)
                    child.X = element.W - child.X - child.W;
            }
            y += row + gap;
        }
    }

    void Document::ClampScroll(Element& element)
    {
        const float left = YGNodeLayoutGetPadding(element.Node, YGEdgeLeft) + YGNodeLayoutGetPadding(element.Node, YGEdgeRight);
        const float top = YGNodeLayoutGetPadding(element.Node, YGEdgeTop) + YGNodeLayoutGetPadding(element.Node, YGEdgeBottom);
        const float mostX = (std::max)(element.ContentW - (element.W - left), 0.0f);
        const float mostY = (std::max)(element.ContentH - (element.H - top), 0.0f);
        element.ScrollToX = (std::clamp)(element.ScrollToX, 0.0f, mostX);
        element.ScrollToY = (std::clamp)(element.ScrollToY, 0.0f, mostY);
        element.ScrollX = (std::clamp)(element.ScrollX, 0.0f, mostX);
        element.ScrollY = (std::clamp)(element.ScrollY, 0.0f, mostY);
        if (element.ScrollX != element.ScrollToX || element.ScrollY != element.ScrollToY)
            ++_moving;
    }

    void Document::ArrangeScroll(Element& element)
    {
        const float left = YGNodeLayoutGetPadding(element.Node, YGEdgeLeft);
        const float top = YGNodeLayoutGetPadding(element.Node, YGEdgeTop);
        const float width = (std::max)(element.W - left - YGNodeLayoutGetPadding(element.Node, YGEdgeRight), 0.0f);
        const float height = (std::max)(element.H - top - YGNodeLayoutGetPadding(element.Node, YGEdgeBottom), 0.0f);
        LayoutInner(element, width, height, element.ContentW, element.ContentH);
        for (Element* child : element.Children)
        {
            child->X = left + YGNodeLayoutGetLeft(child->Node);
            child->Y = top + YGNodeLayoutGetTop(child->Node);
            child->W = YGNodeLayoutGetWidth(child->Node);
            child->H = YGNodeLayoutGetHeight(child->Node);
        }
        ClampScroll(element);
    }

    void Document::ArrangeList(Element& element)
    {
        const Look& look = element.Shown;
        const bool mirrored = Has(UIDocumentFlags::RightToLeft);
        const bool sideways = look.Choice(UIProperty::Direction) == static_cast<int32_t>(UIDirection::Horizontal);
        const float left = YGNodeLayoutGetPadding(element.Node, YGEdgeLeft);
        const float top = YGNodeLayoutGetPadding(element.Node, YGEdgeTop);
        const float width = (std::max)(element.W - left - YGNodeLayoutGetPadding(element.Node, YGEdgeRight), 0.0f);
        const float height = (std::max)(element.H - top - YGNodeLayoutGetPadding(element.Node, YGEdgeBottom), 0.0f);
        const int32_t columns = (std::max)(look.Choice(UIProperty::Columns), 1);
        const int32_t count = (std::max)(look.Choice(UIProperty::ItemCount), 0);
        const float gap = look[UIProperty::Gap];
        const float step = (std::max)(look[UIProperty::ItemSize], 1.0f) + gap;
        const float across = (std::max)(((sideways ? height : width) - gap * static_cast<float>(columns - 1)) / static_cast<float>(columns), 0.0f);
        const int32_t rows = (count + columns - 1) / columns;
        const float length = (std::max)(static_cast<float>(rows) * step - gap, 0.0f);
        element.ContentW = sideways ? length : width;
        element.ContentH = sideways ? height : length;
        ClampScroll(element);
        const float scroll = sideways ? element.ScrollX : element.ScrollY;
        const int32_t firstRow = (std::max)(static_cast<int32_t>(std::floor(scroll / step)), 0);
        const int32_t lastRow = static_cast<int32_t>(std::floor((scroll + (sideways ? width : height) - 0.01f) / step));
        element.FirstItem = (std::min)(firstRow * columns, count);
        element.LastItem = (std::min)((lastRow + 1) * columns, count) - 1;
        for (Element* child : element.Children)
        {
            if (!child->Shown.On(UIProperty::Visible))
                continue;
            const int32_t index = child->Shown.Choice(UIProperty::ItemIndex);
            const float along = static_cast<float>(index / columns) * step;
            const float side = static_cast<float>(index % columns) * (across + gap);
            LayoutRoot(*child, sideways ? step - gap : across, true, sideways ? across : step - gap, true);
            child->X = left + (sideways ? along : side);
            child->Y = top + (sideways ? side : along);
            if (mirrored && !sideways)
                child->X = element.W - child->X - child->W;
        }
    }

    void Document::Arrange(Element& element, float absoluteX, float absoluteY)
    {
        switch (element.Type)
        {
        case UIElementType::Canvas:
            ArrangeCanvas(element, absoluteX, absoluteY);
            break;
        case UIElementType::Stack:
        case UIElementType::Document:
            ArrangeStack(element);
            break;
        case UIElementType::Grid:
            ArrangeGrid(element);
            break;
        case UIElementType::Scroll:
            ArrangeScroll(element);
            break;
        case UIElementType::List:
            ArrangeList(element);
            break;
        default:
            for (Element* child : element.Children)
            {
                child->X = YGNodeLayoutGetLeft(child->Node);
                child->Y = YGNodeLayoutGetTop(child->Node);
                child->W = YGNodeLayoutGetWidth(child->Node);
                child->H = YGNodeLayoutGetHeight(child->Node);
            }
            break;
        }
        const Look& look = element.Shown;
        const float inside = element.W - YGNodeLayoutGetPadding(element.Node, YGEdgeLeft) - YGNodeLayoutGetPadding(element.Node, YGEdgeRight);
        const bool dots = look.Choice(UIProperty::Overflow) == static_cast<int32_t>(UIOverflow::Ellipsis);
        if (element.Type == UIElementType::Text)
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, (std::max)(inside, 0.0f), look.On(UIProperty::WrapText),
                static_cast<uint32_t>((std::max)(look.Choice(UIProperty::MaxLines), 0)), dots, element.Lines);
        else if (element.Type == UIElementType::Button)
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, (std::max)(inside, 0.0f), false, 0, dots, element.Lines);
        else if (element.Type == UIElementType::Toggle || element.Type == UIElementType::InputIcon || element.Type == UIElementType::Input)
            _host.Fonts().BreakLines(element.Shaped, element.ShapedStyle, -1.0f, false, 1, false, element.Lines);
        for (Element* child : element.Children)
            if (child->Shown.On(UIProperty::Visible))
                Arrange(*child, absoluteX + child->X, absoluteY + child->Y);
    }

    void Document::Resize(float width, float height, const float* reference, float userScale, const float* insets)
    {
        const float own = Desc.Scale > 0.0f ? Desc.Scale : 1.0f;
        const float referenceWidth = Desc.ReferenceWidth > 0.0f ? Desc.ReferenceWidth : reference[0];
        const float referenceHeight = Desc.ReferenceHeight > 0.0f ? Desc.ReferenceHeight : reference[1];
        float scale = own * userScale;
        if (!Has(UIDocumentFlags::FixedPixels) && !Has(UIDocumentFlags::World))
            scale *= (std::min)(width / (std::max)(referenceWidth, 1.0f), height / (std::max)(referenceHeight, 1.0f));
        scale = (std::max)(scale, 0.01f);
        const float safe[4] = { insets[0] / scale, insets[1] / scale, insets[2] / scale, insets[3] / scale };
        if (scale == _scale && width == _viewWidth && height == _viewHeight && std::equal(safe, safe + 4, _safe))
            return;
        _scale = scale;
        _viewWidth = width;
        _viewHeight = height;
        _width = width / scale;
        _height = height / scale;
        std::copy(safe, safe + 4, _safe);
        _layout = true;
        _draw = true;
    }

    void Document::Refresh()
    {
        if (!_root)
            return;
        if (_values)
        {
            _values = false;
            Resolve(*_root, true);
        }
        const uint32_t fonts = _host.Fonts().Version();
        if (fonts != _fontVersion)
        {
            _fontVersion = fonts;
            _layout = true;
        }
        if (_structure)
        {
            _structure = false;
            Rebuild(*_root);
        }
        if (!_layout || _width <= 0.0f || _height <= 0.0f)
            return;
        _layout = false;
        _draw = true;
        ApplyLayout(*_root);
        MarkDirtyLeaves(*_root);
        _root->X = 0.0f;
        _root->Y = 0.0f;
        LayoutRoot(*_root, _width, true, _height, true);
        Arrange(*_root, 0.0f, 0.0f);
    }

    bool Document::Uses(const std::string& image) const
    {
        return std::any_of(_elements.begin(), _elements.end(), [&](const auto& entry) { return entry.second->Text(TextSlot::Image) == image || entry.second->Text(TextSlot::Mask) == image; });
    }

    void Document::ImageChanged()
    {
        _layout = true;
        _draw = true;
    }
}
