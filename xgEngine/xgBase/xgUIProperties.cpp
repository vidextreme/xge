// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgUI.h"

namespace xg::ui
{
    namespace
    {
        constexpr uint32_t Bit(UIElementType type) { return 1u << static_cast<uint32_t>(type); }

        constexpr UIPropertyFlags operator|(UIPropertyFlags a, UIPropertyFlags b)
        {
            return static_cast<UIPropertyFlags>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b));
        }

        constexpr uint32_t AllTypes = (1u << static_cast<uint32_t>(UIElementType::Count)) - 1u;
        constexpr uint32_t ScrollTypes = Bit(UIElementType::Scroll) | Bit(UIElementType::List);
        constexpr uint32_t FlowTypes = Bit(UIElementType::Row) | Bit(UIElementType::Column) | Bit(UIElementType::Grid) | Bit(UIElementType::Button) | ScrollTypes;
        constexpr uint32_t LineTypes = Bit(UIElementType::Row) | Bit(UIElementType::Column) | Bit(UIElementType::Grid) | Bit(UIElementType::Stack)
            | Bit(UIElementType::Button) | Bit(UIElementType::Scroll);
        constexpr uint32_t BoxTypes = Bit(UIElementType::Canvas) | Bit(UIElementType::Row) | Bit(UIElementType::Column) | Bit(UIElementType::Grid)
            | Bit(UIElementType::Stack) | Bit(UIElementType::Button) | Bit(UIElementType::Document);
        constexpr uint32_t PadTypes = BoxTypes | ScrollTypes | Bit(UIElementType::Text) | Bit(UIElementType::Input);
        constexpr uint32_t TextTypes = Bit(UIElementType::Text) | Bit(UIElementType::Button) | Bit(UIElementType::Toggle) | Bit(UIElementType::Input)
            | Bit(UIElementType::InputIcon);

        constexpr uint32_t ShadowTypes = AllTypes & ~(Bit(UIElementType::Text) | Bit(UIElementType::InputIcon));

        constexpr UIPropertyInfo _properties[] = {
            { UIProperty::Visible, UIValueKind::Bool, UIPropertyCard::Element, UIPropertyFlags::Layout, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Visible", "Visible", "Hidden elements take no space and no input.", nullptr },
            { UIProperty::Enabled, UIValueKind::Bool, UIPropertyCard::Element, UIPropertyFlags::None, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Enabled", "Enabled", "Off: no input, and it looks Disabled, as does everything in it.", nullptr },
            { UIProperty::AnchorX, UIValueKind::Choice, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 3.0f, "AnchorX", "Anchor X", "The side of the Canvas it keeps its distance from. Stretch keeps both.", "Start|Center|End|Stretch" },
            { UIProperty::AnchorY, UIValueKind::Choice, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 3.0f, "AnchorY", "Anchor Y", "The edge of the Canvas it keeps its distance from. Stretch keeps both.", "Start|Center|End|Stretch" },
            { UIProperty::X, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "X", "X", "Distance from the anchor, in UI pixels.", nullptr },
            { UIProperty::Y, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "Y", "Y", "Distance from the anchor, in UI pixels.", nullptr },
            { UIProperty::EndX, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "EndX", "End X", "With Stretch: distance from the end side.", nullptr },
            { UIProperty::EndY, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "EndY", "End Y", "With Stretch: distance from the bottom.", nullptr },
            { UIProperty::SafeArea, UIValueKind::Bool, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::InCanvas, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "SafeArea", "Safe Area", "Keeps clear of notches and rounded corners of the screen.", nullptr },
            { UIProperty::WidthMode, UIValueKind::Choice, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "WidthMode", "Width", "Fixed: a number. Fit: as wide as its content. Fill: the room there is.", "Fixed|Fit|Fill" },
            { UIProperty::Width, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable, AllTypes,
              { 200.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "Width", "Width Value", "In UI pixels, with Fixed.", nullptr },
            { UIProperty::HeightMode, UIValueKind::Choice, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "HeightMode", "Height", "Fixed: a number. Fit: as high as its content. Fill: the room there is.", "Fixed|Fit|Fill" },
            { UIProperty::Height, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::Animatable, AllTypes,
              { 60.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "Height", "Height Value", "In UI pixels, with Fixed.", nullptr },
            { UIProperty::MinWidth, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "MinWidth", "Min Width", "0 = no limit.", nullptr },
            { UIProperty::MinHeight, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "MinHeight", "Min Height", "0 = no limit.", nullptr },
            { UIProperty::MaxWidth, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "MaxWidth", "Max Width", "0 = no limit.", nullptr },
            { UIProperty::MaxHeight, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "MaxHeight", "Max Height", "0 = no limit.", nullptr },
            { UIProperty::Grow, UIValueKind::Number, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::InFlow, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100.0f, "Grow", "Share", "With Fill: how much of the free room it takes compared with the others.", nullptr },
            { UIProperty::AlignSelf, UIValueKind::Choice, UIPropertyCard::Placement, UIPropertyFlags::Layout | UIPropertyFlags::InFlow, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 4.0f, "AlignSelf", "Align Self", "How it lies across the direction of its container.", "Auto|Start|Center|End|Stretch" },
            { UIProperty::PaddingStart, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, PadTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "PaddingStart", "Padding Start", "Room between its edge and its content.", nullptr },
            { UIProperty::PaddingTop, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, PadTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "PaddingTop", "Padding Top", "Room between its edge and its content.", nullptr },
            { UIProperty::PaddingEnd, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, PadTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "PaddingEnd", "Padding End", "Room between its edge and its content.", nullptr },
            { UIProperty::PaddingBottom, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, PadTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "PaddingBottom", "Padding Bottom", "Room between its edge and its content.", nullptr },
            { UIProperty::Gap, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout | UIPropertyFlags::Animatable, FlowTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "Gap", "Gap", "Room between the children.", nullptr },
            { UIProperty::Align, UIValueKind::Choice, UIPropertyCard::Layout, UIPropertyFlags::Layout, LineTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 3.0f, "Align", "Align", "How the children lie across the direction.", "Start|Center|End|Stretch" },
            { UIProperty::Justify, UIValueKind::Choice, UIPropertyCard::Layout, UIPropertyFlags::Layout, Bit(UIElementType::Row) | Bit(UIElementType::Column),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 3.0f, "Justify", "Justify", "Where the children go along the direction when there is room left.", "Start|Center|End|Space Between" },
            { UIProperty::Wrap, UIValueKind::Bool, UIPropertyCard::Layout, UIPropertyFlags::Layout, Bit(UIElementType::Row) | Bit(UIElementType::Column),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Wrap", "Wrap", "Children that do not fit go to a new line.", nullptr },
            { UIProperty::Columns, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout, Bit(UIElementType::Grid) | Bit(UIElementType::List),
              { 3.0f, 0.0f, 0.0f, 0.0f }, 1.0f, 100.0f, "Columns", "Columns", "How many children are side by side.", nullptr },
            { UIProperty::Clip, UIValueKind::Bool, UIPropertyCard::Layout, UIPropertyFlags::None, BoxTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Clip", "Clip Content", "Cuts off what reaches past its edges.", nullptr },
            { UIProperty::Direction, UIValueKind::Choice, UIPropertyCard::Layout, UIPropertyFlags::Layout, ScrollTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "Direction", "Direction", "The way it scrolls, and its children follow each other.", "Vertical|Horizontal|Both" },
            { UIProperty::ItemSize, UIValueKind::Number, UIPropertyCard::Layout, UIPropertyFlags::Layout, Bit(UIElementType::List),
              { 60.0f, 0.0f, 0.0f, 0.0f }, 1.0f, 100000.0f, "ItemSize", "Item Size", "The height of an item, or its width in a horizontal list.", nullptr },
            { UIProperty::Text, UIValueKind::Text, UIPropertyCard::Text, UIPropertyFlags::Layout, Bit(UIElementType::Text) | Bit(UIElementType::Button) | Bit(UIElementType::Toggle) | Bit(UIElementType::Input),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Text", "Text", "What it says. {Slot > Component.Member} shows a value.", nullptr },
            { UIProperty::TextKey, UIValueKind::Text, UIPropertyCard::Text, UIPropertyFlags::Layout, Bit(UIElementType::Text) | Bit(UIElementType::Button) | Bit(UIElementType::Toggle),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "TextKey", "Text Key", "The key of a translated text, used in place of the text.", nullptr },
            { UIProperty::Placeholder, UIValueKind::Text, UIPropertyCard::Text, UIPropertyFlags::None, Bit(UIElementType::Input),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Placeholder", "Placeholder", "Shown while it is empty.", nullptr },
            { UIProperty::Font, UIValueKind::Font, UIPropertyCard::Text, UIPropertyFlags::Layout | UIPropertyFlags::Styled, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Font", "Font", "None = the default font.", nullptr },
            { UIProperty::FontSize, UIValueKind::Number, UIPropertyCard::Text, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, TextTypes,
              { 24.0f, 0.0f, 0.0f, 0.0f }, 1.0f, 1000.0f, "FontSize", "Text Size", "In UI pixels.", nullptr },
            { UIProperty::Bold, UIValueKind::Bool, UIPropertyCard::Text, UIPropertyFlags::Layout | UIPropertyFlags::Styled, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Bold", "Bold", "The bold cut of the font.", nullptr },
            { UIProperty::TextAlign, UIValueKind::Choice, UIPropertyCard::Text, UIPropertyFlags::Styled, Bit(UIElementType::Text) | Bit(UIElementType::Button) | Bit(UIElementType::Input),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "TextAlign", "Text Align", "Start is the left in languages written from left to right.", "Start|Center|End" },
            { UIProperty::TextVertical, UIValueKind::Choice, UIPropertyCard::Text, UIPropertyFlags::Styled, Bit(UIElementType::Text),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "TextVertical", "Vertical", "Where the text is when its box is higher.", "Top|Center|Bottom" },
            { UIProperty::WrapText, UIValueKind::Bool, UIPropertyCard::Text, UIPropertyFlags::Layout, Bit(UIElementType::Text),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "WrapText", "Wrap Text", "Goes on in a new line where the box ends.", nullptr },
            { UIProperty::Overflow, UIValueKind::Choice, UIPropertyCard::Text, UIPropertyFlags::None, Bit(UIElementType::Text) | Bit(UIElementType::Button),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "Overflow", "Overflow", "What happens to text that does not fit.", "Visible|Clip|Ellipsis" },
            { UIProperty::MaxLines, UIValueKind::Number, UIPropertyCard::Text, UIPropertyFlags::Layout, Bit(UIElementType::Text),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1000.0f, "MaxLines", "Max Lines", "0 = no limit.", nullptr },
            { UIProperty::LineHeight, UIValueKind::Number, UIPropertyCard::Text, UIPropertyFlags::Layout | UIPropertyFlags::Styled, Bit(UIElementType::Text),
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.5f, 5.0f, "LineHeight", "Line Height", "Times the height of the font.", nullptr },
            { UIProperty::LetterSpacing, UIValueKind::Number, UIPropertyCard::Text, UIPropertyFlags::Layout | UIPropertyFlags::Animatable | UIPropertyFlags::Styled, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -20.0f, 100.0f, "LetterSpacing", "Letter Spacing", "Extra room after each letter, in UI pixels.", nullptr },
            { UIProperty::Image, UIValueKind::Image, UIPropertyCard::Image, UIPropertyFlags::Styled, Bit(UIElementType::Image) | Bit(UIElementType::Button),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Image", "Image", "The picture it shows. A Button shows it before its text.", nullptr },
            { UIProperty::ImageFit, UIValueKind::Choice, UIPropertyCard::Image, UIPropertyFlags::Styled, Bit(UIElementType::Image) | Bit(UIElementType::Button),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "ImageFit", "Fit", "Contain shows all of it, Cover fills the box and cuts off the rest.", "Stretch|Contain|Cover" },
            { UIProperty::Control, UIValueKind::Text, UIPropertyCard::Image, UIPropertyFlags::Layout, Bit(UIElementType::InputIcon),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Control", "Control", "Submit, Back, or the name of a key or gamepad button.", nullptr },
            { UIProperty::Value, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::Animatable, Bit(UIElementType::Progress) | Bit(UIElementType::Slider) | Bit(UIElementType::Toggle),
              { 0.0f, 0.0f, 0.0f, 0.0f }, -1.0e9f, 1.0e9f, "Value", "Value", "A Toggle is on at 1.", nullptr },
            { UIProperty::Minimum, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::None, Bit(UIElementType::Progress) | Bit(UIElementType::Slider),
              { 0.0f, 0.0f, 0.0f, 0.0f }, -1.0e9f, 1.0e9f, "Minimum", "Minimum", "The value at its start.", nullptr },
            { UIProperty::Maximum, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::None, Bit(UIElementType::Progress) | Bit(UIElementType::Slider),
              { 1.0f, 0.0f, 0.0f, 0.0f }, -1.0e9f, 1.0e9f, "Maximum", "Maximum", "The value at its end.", nullptr },
            { UIProperty::Step, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::None, Bit(UIElementType::Slider),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0e9f, "Step", "Step", "0 = any value.", nullptr },
            { UIProperty::MaxLength, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::None, Bit(UIElementType::Input),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100000.0f, "MaxLength", "Max Length", "In letters. 0 = no limit.", nullptr },
            { UIProperty::Password, UIValueKind::Bool, UIPropertyCard::Value, UIPropertyFlags::None, Bit(UIElementType::Input),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Password", "Password", "Shows dots in place of the letters.", nullptr },
            { UIProperty::Fill, UIValueKind::Color, UIPropertyCard::Colors, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Fill", "Fill", "Its background. For an Image, the color behind it.", nullptr },
            { UIProperty::FillOpacity, UIValueKind::Number, UIPropertyCard::Colors, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "FillOpacity", "Fill Opacity", "How much of the fill shows, without changing what is in it.", nullptr },
            { UIProperty::Color, UIValueKind::Color, UIPropertyCard::Colors, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes | Bit(UIElementType::Image) | Bit(UIElementType::Progress) | Bit(UIElementType::Slider),
              { 1.0f, 1.0f, 1.0f, 1.0f }, 0.0f, 1.0f, "Color", "Color", "Of the text, the picture or the filled part.", nullptr },
            { UIProperty::Outline, UIValueKind::Color, UIPropertyCard::Colors, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Outline", "Outline", "The colour of the line around it.", nullptr },
            { UIProperty::OutlineWidth, UIValueKind::Number, UIPropertyCard::Shape, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 2.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1000.0f, "OutlineWidth", "Outline Width", "In UI pixels, inside its edge.", nullptr },
            { UIProperty::Corners, UIValueKind::Number, UIPropertyCard::Shape, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 10000.0f, "Corners", "Corners", "How round the corners are, in UI pixels.", nullptr },
            { UIProperty::Opacity, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Opacity", "Opacity", "Of the element and everything in it.", nullptr },
            { UIProperty::OffsetX, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "OffsetX", "Offset X", "Moves it without moving its neighbours.", nullptr },
            { UIProperty::OffsetY, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -100000.0f, 100000.0f, "OffsetY", "Offset Y", "Moves it without moving its neighbours.", nullptr },
            { UIProperty::Scale, UIValueKind::Number, UIPropertyCard::Shape, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 1.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100.0f, "Scale", "Scale", "Around the pivot, without moving its neighbours.", nullptr },
            { UIProperty::Rotation, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -36000.0f, 36000.0f, "Rotation", "Rotation", "Degrees around the pivot, clockwise.", nullptr },
            { UIProperty::PivotX, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled, AllTypes,
              { 0.5f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "PivotX", "Pivot X", "0 = start, 1 = end.", nullptr },
            { UIProperty::PivotY, UIValueKind::Number, UIPropertyCard::Motion, UIPropertyFlags::Styled, AllTypes,
              { 0.5f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "PivotY", "Pivot Y", "0 = top, 1 = bottom.", nullptr },
            { UIProperty::Focusable, UIValueKind::Bool, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Focusable", "Focusable", "Keyboard and gamepad can go to it. Buttons and other controls always are.", nullptr },
            { UIProperty::BlockPointer, UIValueKind::Bool, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "BlockPointer", "Block Pointer", "Takes the mouse, so what is behind it gets nothing. Controls always do.", nullptr },
            { UIProperty::NavigateUp, UIValueKind::Element, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "NavigateUp", "Go Up", "Where up leads. None = the nearest one.", nullptr },
            { UIProperty::NavigateDown, UIValueKind::Element, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "NavigateDown", "Go Down", "Where down leads. None = the nearest one.", nullptr },
            { UIProperty::NavigateStart, UIValueKind::Element, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "NavigateStart", "Go Left", "Where left leads. None = the nearest one.", nullptr },
            { UIProperty::NavigateEnd, UIValueKind::Element, UIPropertyCard::Navigation, UIPropertyFlags::None, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "NavigateEnd", "Go Right", "Where right leads. None = the nearest one.", nullptr },
            { UIProperty::ItemCount, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::Layout | UIPropertyFlags::Internal, Bit(UIElementType::List),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0e9f, "ItemCount", "Item Count", "How many items the list has.", nullptr },
            { UIProperty::ItemIndex, UIValueKind::Number, UIPropertyCard::Value, UIPropertyFlags::Layout | UIPropertyFlags::Internal, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0e9f, "ItemIndex", "Item Index", "Which item of its list this is.", nullptr },
            { UIProperty::Gradient, UIValueKind::Choice, UIPropertyCard::Effects, UIPropertyFlags::Styled, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "Gradient", "Gradient", "The fill goes over into another color.", "None|Linear|Radial" },
            { UIProperty::FillEnd, UIValueKind::Color, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "FillEnd", "End Color", "What the fill ends with: at the far side, or at the edges with Radial.", nullptr },
            { UIProperty::GradientAngle, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, AllTypes,
              { 90.0f, 0.0f, 0.0f, 0.0f }, -36000.0f, 36000.0f, "GradientAngle", "Angle", "Degrees, clockwise: 0 goes from left to right, 90 from top to bottom.", nullptr },
            { UIProperty::Shadow, UIValueKind::Color, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, ShadowTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 1.0f, "Shadow", "Shadow", "Falls behind the element. A bright one without a distance is a glow.", nullptr },
            { UIProperty::ShadowX, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, ShadowTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -10000.0f, 10000.0f, "ShadowX", "Shadow X", "How far it lies to the right, in UI pixels.", nullptr },
            { UIProperty::ShadowY, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, ShadowTypes,
              { 4.0f, 0.0f, 0.0f, 0.0f }, -10000.0f, 10000.0f, "ShadowY", "Shadow Y", "How far it lies below, in UI pixels.", nullptr },
            { UIProperty::ShadowBlur, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, ShadowTypes,
              { 12.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 500.0f, "ShadowBlur", "Shadow Blur", "How soft its edge is, in UI pixels.", nullptr },
            { UIProperty::ShadowSpread, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, ShadowTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -1000.0f, 1000.0f, "ShadowSpread", "Shadow Spread", "How much larger than the element it is, on each side.", nullptr },
            { UIProperty::BackgroundBlur, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, BoxTypes | ScrollTypes | Bit(UIElementType::Image),
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 200.0f, "BackgroundBlur", "Background Blur", "Blurs the game and the UI behind it, in UI pixels. Shows through a fill that lets some light through.", nullptr },
            { UIProperty::SoftEdge, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, BoxTypes | ScrollTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 10000.0f, "SoftEdge", "Soft Edge", "Its content fades out towards the edges it is cut off at, over so many UI pixels.", nullptr },
            { UIProperty::Mask, UIValueKind::Image, UIPropertyCard::Effects, UIPropertyFlags::Styled, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "Mask", "Mask", "A picture whose alpha decides how much shows of the element and everything in it.", nullptr },
            { UIProperty::MaskFit, UIValueKind::Choice, UIPropertyCard::Effects, UIPropertyFlags::Styled, AllTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 2.0f, "MaskFit", "Mask Fit", "Contain shows all of the picture, Cover fills the box.", "Stretch|Contain|Cover" },
            { UIProperty::TextOutline, UIValueKind::Color, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "TextOutline", "Text Outline", "The colour of a line around its letters. None while it is clear.", nullptr },
            { UIProperty::TextOutlineWidth, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 2.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100.0f, "TextOutlineWidth", "Text Outline Width", "In UI pixels, up to about a sixth of the text size.", nullptr },
            { UIProperty::TextShadow, UIValueKind::Color, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, "TextShadow", "Text Shadow", "A shadow under its letters, or a glow around them when it has no offset.", nullptr },
            { UIProperty::TextShadowX, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 0.0f, 0.0f, 0.0f, 0.0f }, -1000.0f, 1000.0f, "TextShadowX", "Text Shadow X", "How far to the right it lies.", nullptr },
            { UIProperty::TextShadowY, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 2.0f, 0.0f, 0.0f, 0.0f }, -1000.0f, 1000.0f, "TextShadowY", "Text Shadow Y", "How far down it lies.", nullptr },
            { UIProperty::TextShadowBlur, UIValueKind::Number, UIPropertyCard::Effects, UIPropertyFlags::Styled | UIPropertyFlags::Animatable, TextTypes,
              { 4.0f, 0.0f, 0.0f, 0.0f }, 0.0f, 100.0f, "TextShadowBlur", "Text Shadow Blur", "How soft its edge is, in UI pixels.", nullptr },
        };
        static_assert(sizeof(_properties) / sizeof(_properties[0]) == static_cast<size_t>(UIProperty::Count), "Every UIProperty needs a row");

        constexpr bool InOrder()
        {
            for (size_t i = 0; i < static_cast<size_t>(UIProperty::Count); ++i)
                if (_properties[i].Id != static_cast<UIProperty>(i))
                    return false;
            return true;
        }
        static_assert(InOrder(), "The rows follow the order of UIProperty");

        constexpr const char* _typeNames[] = { "Canvas", "Row", "Column", "Grid", "Stack", "Scroll", "List", "Text", "Image", "Button", "Progress", "Slider", "Toggle", "Input", "InputIcon", "Document" };
        static_assert(sizeof(_typeNames) / sizeof(_typeNames[0]) == static_cast<size_t>(UIElementType::Count));

        constexpr const char* _stateNames[] = { "Normal", "Checked", "Custom0", "Custom1", "Custom2", "Custom3", "Custom4", "Custom5", "Custom6",
            "Custom7", "Focus", "Hover", "Pressed", "Disabled" };
        static_assert(sizeof(_stateNames) / sizeof(_stateNames[0]) == static_cast<size_t>(UIState::Count));
    }

    const UIPropertyInfo* GetUIPropertyInfo(uint32_t property)
    {
        return property < static_cast<uint32_t>(UIProperty::Count) ? &_properties[property] : nullptr;
    }

    const char* GetUIElementTypeName(uint32_t type)
    {
        return type < static_cast<uint32_t>(UIElementType::Count) ? _typeNames[type] : nullptr;
    }

    void GetUIPropertyDefault(UIElementType type, UIProperty property, float* value)
    {
        const UIPropertyInfo* info = GetUIPropertyInfo(static_cast<uint32_t>(property));
        for (int i = 0; i < 4; ++i)
            value[i] = info ? info->Default[i] : 0.0f;
        if (type == UIElementType::Button && (property == UIProperty::Align || property == UIProperty::TextAlign))
            value[0] = static_cast<float>(UIAlign::Center);
        if (type == UIElementType::Input && (property == UIProperty::PaddingStart || property == UIProperty::PaddingEnd))
            value[0] = 12.0f;
        if (type == UIElementType::List && property == UIProperty::Columns)
            value[0] = 1.0f;
        if (type == UIElementType::Image && property == UIProperty::ImageFit)
            value[0] = static_cast<float>(UIImageFit::Contain);
    }

    const char* GetUIStateName(uint32_t state)
    {
        return state < static_cast<uint32_t>(UIState::Count) ? _stateNames[state] : nullptr;
    }
}
