// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests the game UI system without a renderer: where elements are laid out, what a point hits, and what input does.

#include <cstring>
#include <memory>
#include <string>
#include <vector>
#include "Verify.h"
#include "../../../xgUI/UISystemFactory.h"
#include "xgEvent.h"
#include "xgInput.h"
#include "xgUI.h"

using namespace xg;
using namespace xg::ui;

namespace
{
    constexpr uint32_t Module = 1;

    struct Rig
    {
        std::unique_ptr<UISystem> Owner;
        UISystem& UI;

        explicit Rig(float width = 1920.0f, float height = 1080.0f)
            : Owner(static_cast<UISystem*>(NewUISystem(nullptr, Module))), UI(*Owner)
        {
            UI.SetGameViewRect(7, 100.0f, 50.0f, width, height);
            UI.SetInputActive(true);
        }

        uint32_t Document(UIDocumentFlags flags = UIDocumentFlags::None, int32_t order = 0, uint32_t* root = nullptr)
        {
            UIDocumentDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Flags = flags;
            desc.Order = order;
            const uint32_t document = UI.CreateDocument(Module, &desc);
            const uint32_t top = UI.CreateElement(document, 0, UIElementType::Canvas, 0);
            Set(document, top, UIProperty::WidthMode, static_cast<float>(UISize::Fill));
            Set(document, top, UIProperty::HeightMode, static_cast<float>(UISize::Fill));
            if (root)
                *root = top;
            return document;
        }

        void Set(uint32_t document, uint32_t element, UIProperty property, float x, float y = 0.0f, float z = 0.0f, float w = 0.0f, UIState state = UIState::Normal)
        {
            const float value[4] = { x, y, z, w };
            UI.SetValue(document, element, state, property, value);
        }

        uint32_t Box(uint32_t document, uint32_t parent, UIElementType type, float x, float y, float width, float height)
        {
            const uint32_t element = UI.CreateElement(document, parent, type, ~0u);
            Set(document, element, UIProperty::X, x);
            Set(document, element, UIProperty::Y, y);
            Set(document, element, UIProperty::Width, width);
            Set(document, element, UIProperty::Height, height);
            return element;
        }

        void Frame(float dt = 0.016f) { UI.Update(nullptr, dt, dt); }

        UIElementInfo Info(uint32_t document, uint32_t element)
        {
            UIElementInfo info = {};
            info.Size = sizeof(info);
            UI.GetElementInfo(document, element, &info);
            return info;
        }

        bool At(uint32_t document, uint32_t element, float x, float y, float width, float height)
        {
            const UIElementInfo info = Info(document, element);
            const auto close = [](float a, float b) { return a - b < 0.6f && b - a < 0.6f; };
            const bool ok = close(info.X, x) && close(info.Y, y) && close(info.Width, width) && close(info.Height, height);
            if (!ok)
                printf("     at %.2f, %.2f, %.2f x %.2f, expected %.2f, %.2f, %.2f x %.2f\n", info.X, info.Y, info.Width, info.Height, x, y, width, height);
            return ok;
        }

        void Send(const std::vector<xgEvent>& events)
        {
            UI.UpdateInput(nullptr, nullptr, events.data(), static_cast<int32_t>(events.size()), 0.016f);
            Frame();
        }

        // x and y are pixels of the window.
        void Mouse(int x, int y, int button = 0)
        {
            std::vector<xgEvent> events;
            xgEvent move = {};
            move.Type = xgEventType::MouseMove;
            move.MouseMove.X = x;
            move.MouseMove.Y = y;
            events.push_back(move);
            if (button != 0)
            {
                xgEvent press = {};
                press.Type = button > 0 ? xgEventType::MouseButtonDown : xgEventType::MouseButtonUp;
                press.MouseButton.Button = xgMouseButton::Left;
                events.push_back(press);
            }
            Send(events);
        }

        void Key(xgKey key)
        {
            xgEvent down = {};
            down.Type = xgEventType::KeyDown;
            down.Key.Code = key;
            xgEvent up = down;
            up.Type = xgEventType::KeyUp;
            Send({ down, up });
        }

        int Count(UIEventType type, uint32_t element = 0)
        {
            UIEvent events[64];
            const uint32_t count = UI.TakeEvents(Module, events, 64);
            int found = 0;
            for (uint32_t i = 0; i < count; ++i)
                found += events[i].Type == type && (element == 0 || events[i].Element == element) ? 1 : 0;
            return found;
        }

        UIStatus Status()
        {
            UIStatus status = {};
            status.Size = sizeof(status);
            UI.GetStatus(&status);
            return status;
        }
    };

    void TestCanvas()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t start = rig.Box(document, root, UIElementType::Image, 40, 30, 200, 100);
        const uint32_t end = rig.Box(document, root, UIElementType::Image, 0, 0, 200, 100);
        rig.Set(document, end, UIProperty::AnchorX, static_cast<float>(UIAnchor::End));
        rig.Set(document, end, UIProperty::AnchorY, static_cast<float>(UIAnchor::End));
        rig.Set(document, end, UIProperty::X, 40);
        rig.Set(document, end, UIProperty::Y, 30);
        const uint32_t center = rig.Box(document, root, UIElementType::Image, 0, 0, 200, 100);
        rig.Set(document, center, UIProperty::AnchorX, static_cast<float>(UIAnchor::Center));
        rig.Set(document, center, UIProperty::AnchorY, static_cast<float>(UIAnchor::Center));
        const uint32_t wide = rig.Box(document, root, UIElementType::Image, 100, 200, 5, 20);
        rig.Set(document, wide, UIProperty::AnchorX, static_cast<float>(UIAnchor::Stretch));
        rig.Set(document, wide, UIProperty::EndX, 300);
        rig.Frame();
        XG_CHECK(rig.At(document, root, 0, 0, 1920, 1080));
        XG_CHECK(rig.At(document, start, 40, 30, 200, 100));
        XG_CHECK(rig.At(document, end, 1680, 950, 200, 100));
        XG_CHECK(rig.At(document, center, 860, 490, 200, 100));
        XG_CHECK(rig.At(document, wide, 100, 200, 1520, 20));
        const float insets[4] = { 50, 20, 60, 10 };
        rig.UI.SetSafeArea(insets);
        rig.Set(document, start, UIProperty::SafeArea, 1);
        rig.Set(document, end, UIProperty::SafeArea, 1);
        rig.Frame();
        XG_CHECK(rig.At(document, start, 90, 50, 200, 100));
        XG_CHECK(rig.At(document, end, 1620, 940, 200, 100));
        UIDocumentDesc desc = {};
        desc.Size = sizeof(desc);
        desc.Flags = UIDocumentFlags::RightToLeft;
        rig.UI.SetDocument(document, &desc);
        rig.Set(document, start, UIProperty::SafeArea, 0);
        rig.Frame();
        XG_VERIFY("start is on the right in a right to left document", rig.At(document, start, 1680, 30, 200, 100));
    }

    void TestFlow()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t row = rig.Box(document, root, UIElementType::Row, 100, 100, 600, 80);
        rig.Set(document, row, UIProperty::Gap, 10);
        rig.Set(document, row, UIProperty::PaddingStart, 20);
        rig.Set(document, row, UIProperty::PaddingEnd, 20);
        rig.Set(document, row, UIProperty::Align, static_cast<float>(UIAlign::Center));
        const uint32_t a = rig.Box(document, row, UIElementType::Image, 0, 0, 100, 40);
        const uint32_t b = rig.Box(document, row, UIElementType::Image, 0, 0, 100, 60);
        rig.Set(document, b, UIProperty::WidthMode, static_cast<float>(UISize::Fill));
        const uint32_t column = rig.Box(document, root, UIElementType::Column, 100, 300, 300, 0);
        rig.Set(document, column, UIProperty::HeightMode, static_cast<float>(UISize::Fit));
        rig.Set(document, column, UIProperty::Gap, 5);
        const uint32_t c = rig.Box(document, column, UIElementType::Image, 0, 0, 100, 40);
        const uint32_t d = rig.Box(document, column, UIElementType::Image, 0, 0, 100, 40);
        const uint32_t grid = rig.Box(document, root, UIElementType::Grid, 800, 100, 320, 400);
        rig.Set(document, grid, UIProperty::Columns, 3);
        rig.Set(document, grid, UIProperty::Gap, 10);
        std::vector<uint32_t> cells;
        for (int i = 0; i < 4; ++i)
        {
            cells.push_back(rig.Box(document, grid, UIElementType::Image, 0, 0, 100, 50));
            rig.Set(document, cells.back(), UIProperty::WidthMode, static_cast<float>(UISize::Fill));
        }
        const uint32_t stack = rig.Box(document, root, UIElementType::Stack, 100, 600, 200, 100);
        const uint32_t over = rig.Box(document, stack, UIElementType::Image, 0, 0, 50, 50);
        rig.Frame();
        XG_CHECK(rig.At(document, a, 120, 120, 100, 40));
        XG_CHECK(rig.At(document, b, 230, 110, 450, 60));
        XG_CHECK(rig.At(document, column, 100, 300, 300, 85));
        XG_CHECK(rig.At(document, d, 100, 345, 100, 40));
        XG_CHECK(rig.At(document, cells[0], 800, 100, 100, 50));
        XG_CHECK(rig.At(document, cells[2], 1020, 100, 100, 50));
        XG_CHECK(rig.At(document, cells[3], 800, 160, 100, 50));
        const UIElementInfo inside = rig.Info(document, over);
        XG_CHECK(inside.X >= 100 && inside.X + inside.Width <= 300.5f && inside.Y >= 600);
        rig.Set(document, c, UIProperty::Visible, 0);
        rig.Frame();
        XG_VERIFY("a hidden element takes no room", rig.At(document, d, 100, 300, 100, 40));
        rig.UI.MoveElement(document, d, row, 0);
        rig.Frame();
        XG_VERIFY("a moved element is laid out by its new parent", rig.At(document, d, 120, 120, 100, 40));
        rig.UI.DestroyElement(document, row);
        XG_CHECK(rig.Info(document, d).Width == 0.0f || !rig.Info(document, d).Shown);
    }

    void TestScale()
    {
        Rig rig(960.0f, 540.0f);
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t box = rig.Box(document, root, UIElementType::Button, 100, 100, 200, 100);
        rig.Frame();
        float width = 0, height = 0, scale = 0;
        rig.UI.GetDocumentSize(document, &width, &height, &scale);
        XG_CHECK_NEAR(width, 1920, 0.5);
        XG_CHECK_NEAR(height, 1080, 0.5);
        XG_CHECK_NEAR(scale, 0.5, 0.001);
        rig.Mouse(100 + 60, 50 + 60);
        XG_VERIFY("the pointer is scaled to the document", rig.Status().HoverElement == box);
        rig.UI.SetUserScale(2.0f);
        rig.Frame();
        rig.UI.GetDocumentSize(document, &width, &height, &scale);
        XG_CHECK_NEAR(width, 960, 0.5);
        XG_CHECK_NEAR(scale, 1.0, 0.001);
        rig.UI.SetUserScale(1.0f);
        rig.UI.SetGameViewRect(7, 0, 0, 1000, 1080);
        rig.Frame();
        rig.UI.GetDocumentSize(document, &width, &height, &scale);
        XG_VERIFY("a narrow screen fits the width and gets taller", width > 1919 && height > 2000);
    }

    void TestPointer()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t button = rig.Box(document, root, UIElementType::Button, 100, 100, 200, 100);
        const uint32_t picture = rig.Box(document, root, UIElementType::Image, 150, 100, 50, 50);
        rig.Frame();
        XG_CHECK(rig.UI.HitTest(document, 160, 110, false) == picture);
        XG_CHECK(rig.UI.HitTest(document, 160, 110, true) == button);
        XG_CHECK(rig.UI.HitTest(document, 900, 900, true) == 0);
        rig.Mouse(200 + 60, 50 + 150);
        XG_CHECK(rig.Status().HoverElement == button && rig.Status().PointerOverUI != 0);
        XG_CHECK(rig.Count(UIEventType::HoverStart, button) == 1);
        rig.Mouse(260, 200, 1);
        XG_CHECK((rig.Info(document, button).States & (1u << static_cast<uint32_t>(UIState::Pressed))) != 0);
        rig.Mouse(260, 200, -1);
        XG_CHECK(rig.Count(UIEventType::Click, button) == 1);
        rig.Mouse(260, 200, 1);
        rig.Mouse(1500, 900, -1);
        XG_VERIFY("released outside is no click", rig.Count(UIEventType::Click, button) == 0);
        XG_CHECK(rig.Status().PointerOverUI == 0);
        rig.Set(document, button, UIProperty::Enabled, 0);
        rig.Mouse(260, 200, 1);
        rig.Mouse(260, 200, -1);
        XG_VERIFY("a disabled button isn't clicked", rig.Count(UIEventType::Click, button) == 0);
        rig.Set(document, button, UIProperty::Enabled, 1);
        rig.Set(document, button, UIProperty::OffsetX, 500);
        rig.Frame();
        XG_VERIFY("a moved element is hit where it is drawn", rig.UI.HitTest(document, 700, 150, true) == button && rig.UI.HitTest(document, 110, 190, true) == 0);
        rig.UI.SetInputActive(false);
        rig.Mouse(200 + 600, 50 + 150, 1);
        rig.Mouse(200 + 600, 50 + 150, -1);
        XG_VERIFY("no input outside play", rig.Count(UIEventType::Click, button) == 0);
    }

    void TestFocusAndScreens()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t hud = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t below = rig.Box(hud, root, UIElementType::Button, 100, 100, 200, 100);
        const uint32_t menu = rig.Document(static_cast<UIDocumentFlags>(static_cast<uint32_t>(UIDocumentFlags::Modal) | static_cast<uint32_t>(UIDocumentFlags::CloseOnBack)), 5, &root);
        uint32_t buttons[3];
        for (int i = 0; i < 3; ++i)
            buttons[i] = rig.Box(menu, root, UIElementType::Button, 800, 200.0f + 150.0f * i, 200, 100);
        rig.Frame();
        uint32_t open[4] = {};
        XG_CHECK(rig.UI.GetDocuments(open, 4) == 2 && open[0] == menu);
        rig.Mouse(200 + 60, 200, 1);
        rig.Mouse(200 + 60, 200, -1);
        XG_VERIFY("a modal document blocks what is below", rig.Count(UIEventType::Click, below) == 0);
        rig.UI.SetFocus(menu, buttons[0]);
        rig.Frame();
        rig.UI.SendCommand(menu, UICommand::Down);
        rig.Frame();
        XG_CHECK(rig.Status().FocusElement == buttons[1]);
        rig.Key(xgKey::Down);
        XG_CHECK(rig.Status().FocusElement == buttons[2]);
        rig.Key(xgKey::Enter);
        XG_CHECK(rig.Count(UIEventType::Click, buttons[2]) == 1);
        rig.Set(menu, buttons[2], UIProperty::NavigateUp, static_cast<float>(buttons[0]));
        rig.UI.SendCommand(menu, UICommand::Up);
        rig.Frame();
        XG_VERIFY("a set neighbour wins", rig.Status().FocusElement == buttons[0]);
        rig.Key(xgKey::Escape);
        XG_CHECK(rig.Count(UIEventType::Back) == 1);
        rig.UI.DestroyDocument(menu);
        rig.Frame();
        rig.Mouse(200 + 60, 200, 1);
        rig.Mouse(200 + 60, 200, -1);
        XG_VERIFY("what was below takes input again", rig.Count(UIEventType::Click, below) == 1);
    }

    void TestControls()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t slider = rig.Box(document, root, UIElementType::Slider, 0, 0, 400, 40);
        const uint32_t toggle = rig.Box(document, root, UIElementType::Toggle, 0, 100, 200, 40);
        const uint32_t input = rig.Box(document, root, UIElementType::Input, 0, 200, 400, 40);
        rig.Set(document, slider, UIProperty::Step, 0.25f);
        rig.Frame();
        rig.Mouse(100 + 300, 50 + 20, 1);
        rig.Mouse(100 + 300, 50 + 20, -1);
        float value[4] = {};
        rig.UI.GetValue(document, slider, UIProperty::Value, value);
        XG_CHECK_NEAR(value[0], 0.75, 0.001);
        XG_CHECK(rig.Count(UIEventType::ValueChanged, slider) == 1);
        rig.Mouse(100 + 20, 50 + 120, 1);
        rig.Mouse(100 + 20, 50 + 120, -1);
        rig.UI.GetValue(document, toggle, UIProperty::Value, value);
        XG_CHECK(value[0] == 1.0f && (rig.Info(document, toggle).States & (1u << static_cast<uint32_t>(UIState::Checked))) != 0);
        rig.Set(document, input, UIProperty::MaxLength, 4);
        rig.UI.SetFocus(document, input);
        rig.Send({});
        XG_CHECK(rig.Status().Typing != 0);
        rig.UI.SendText(document, "a\xC3\xB6" "bcd");
        rig.Frame();
        char text[32] = {};
        rig.UI.GetText(document, input, UIProperty::Text, text, sizeof(text));
        XG_VERIFY("at most four letters, counted as letters", std::string(text) == "a\xC3\xB6" "bc");
        rig.Key(xgKey::Backspace);
        rig.UI.GetText(document, input, UIProperty::Text, text, sizeof(text));
        XG_CHECK(std::string(text) == "a\xC3\xB6" "b");
        rig.Key(xgKey::Enter);
        XG_CHECK(rig.Count(UIEventType::Submit, input) == 1);
    }

    void TestScrollAndList()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t scroll = rig.Box(document, root, UIElementType::Scroll, 0, 0, 300, 200);
        const uint32_t tall = rig.Box(document, scroll, UIElementType::Column, 0, 0, 300, 1000);
        const uint32_t button = rig.Box(document, tall, UIElementType::Button, 0, 0, 300, 100);
        rig.Frame();
        XG_CHECK_NEAR(rig.Info(document, scroll).ContentHeight, 1000, 1);
        rig.UI.ScrollTo(document, scroll, 0, 150);
        for (int i = 0; i < 60; ++i)
            rig.Frame();
        XG_VERIFY("scrolled away can't be hit", rig.UI.HitTest(document, 50, 20, true) != button);
        rig.UI.ScrollTo(document, scroll, 0, 100000);
        for (int i = 0; i < 60; ++i)
            rig.Frame();
        XG_CHECK_NEAR(rig.Info(document, scroll).ScrollY, 800, 1);
        rig.UI.ScrollTo(document, scroll, 0, 0);
        for (int i = 0; i < 60; ++i)
            rig.Frame();
        rig.Mouse(100, 150);
        xgEvent wheel = {};
        wheel.Type = xgEventType::MouseWheel;
        wheel.MouseWheel.Y = -2;
        rig.Send({ wheel });
        for (int i = 0; i < 60; ++i)
            rig.Frame();
        XG_VERIFY("the wheel scrolls what is under the mouse", rig.Info(document, scroll).ScrollY > 100);
        const uint32_t list = rig.Box(document, root, UIElementType::List, 400, 0, 300, 200);
        rig.Set(document, list, UIProperty::ItemSize, 50);
        rig.Set(document, list, UIProperty::ItemCount, 10000);
        rig.Frame();
        UIElementInfo info = rig.Info(document, list);
        XG_CHECK(info.FirstItem == 0 && info.LastItem >= 3 && info.LastItem < 12);
        rig.UI.ScrollTo(document, list, 0, 50.0f * 5000.0f);
        for (int i = 0; i < 60; ++i)
            rig.Frame();
        info = rig.Info(document, list);
        XG_CHECK(info.FirstItem > 4980 && info.FirstItem <= 5000 && info.LastItem >= 5003 && info.LastItem < 5020);
    }

    UIDocumentFlags Both(UIDocumentFlags a, UIDocumentFlags b) { return static_cast<UIDocumentFlags>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b)); }

    struct Scene final : UISceneQuery
    {
        bool Wall = false;
        uint64_t Asked = 0;

        bool GetCamera(UICamera* camera) override
        {
            *camera = {};
            camera->Forward[2] = 1.0f;
            camera->Up[1] = 1.0f;
            camera->FieldOfView = 1.5707963f;
            return true;
        }

        bool IsBlocked(const float*, const float*, float, uint32_t layers, uint64_t actor) override
        {
            Asked = actor;
            return Wall && layers == 3;
        }

        uint32_t GetLayer(uint64_t) override { return 0; }
    };

    // A panel 2 metres wide, 2 metres before a camera that sees 90 degrees, has the size of half the view's height on screen.
    void TestWorld()
    {
        Rig rig(1000.0f, 1000.0f);
        Scene scene;
        rig.UI.SetSceneQuery(&scene);
        uint32_t root = 0;
        const uint32_t document = rig.Document(Both(UIDocumentFlags::World, UIDocumentFlags::Modal), 0, &root);
        UISurfaceDesc surface = {};
        surface.Size = sizeof(surface);
        surface.BlockedBy = 3;
        surface.PixelsPerMetre = 100.0f;
        surface.Width = 2.0f;
        surface.Height = 1.0f;
        surface.Actor = 42;
        surface.ToWorld[0] = surface.ToWorld[5] = surface.ToWorld[10] = surface.ToWorld[15] = 1.0f;
        surface.ToWorld[14] = 2.0f;
        rig.UI.SetSurface(document, &surface);
        const uint32_t button = rig.Box(document, root, UIElementType::Button, 0.0f, 0.0f, 100.0f, 100.0f);
        rig.Frame();
        XG_CHECK(rig.At(document, root, 0.0f, 0.0f, 200.0f, 100.0f));

        const auto status = [&]
        {
            UIStatus result = {};
            result.Size = sizeof(result);
            rig.UI.GetStatus(&result);
            return result;
        };
        const auto move = [&](float x, float y, bool down)
        {
            xgEvent events[2] = {};
            events[0].Type = xgEventType::MouseMove;
            events[0].MouseMove.X = static_cast<decltype(events[0].MouseMove.X)>(100.0f + x);
            events[0].MouseMove.Y = static_cast<decltype(events[0].MouseMove.Y)>(50.0f + y);
            events[1].Type = down ? xgEventType::MouseButtonDown : xgEventType::MouseButtonUp;
            events[1].MouseButton.Button = xgMouseButton::Left;
            rig.UI.UpdateInput(nullptr, nullptr, events, 2, 0.016f);
            rig.Frame();
        };
        move(400.0f, 500.0f, false);
        XG_CHECK(status().HoverDocument == document && status().HoverElement == button && status().PointerOverUI != 0 && scene.Asked == 42);
        move(600.0f, 500.0f, false);
        XG_CHECK(status().PointerOverUI == 0 && status().HoverElement == 0);
        move(200.0f, 500.0f, false);
        XG_CHECK(status().PointerOverUI == 0);

        UIEvent events[16];
        rig.UI.TakeEvents(Module, events, 16);
        move(400.0f, 500.0f, true);
        move(400.0f, 500.0f, false);
        bool clicked = false;
        const uint32_t sent = rig.UI.TakeEvents(Module, events, 16);
        for (uint32_t i = 0; i < sent; ++i)
            clicked |= events[i].Type == UIEventType::Click && events[i].Element == button;
        XG_CHECK(clicked && status().FocusDocument == 0);

        // Released away from it: held until then, not clicked.
        move(400.0f, 500.0f, true);
        move(900.0f, 500.0f, true);
        XG_CHECK(status().PointerOverUI != 0);
        move(900.0f, 500.0f, false);
        clicked = false;
        const uint32_t more = rig.UI.TakeEvents(Module, events, 16);
        for (uint32_t i = 0; i < more; ++i)
            clicked |= events[i].Type == UIEventType::Click;
        XG_CHECK(!clicked);

        scene.Wall = true;
        move(400.0f, 500.0f, false);
        XG_CHECK(status().PointerOverUI == 0);
        scene.Wall = false;
        surface.MaxDistance = 1.5f;
        rig.UI.SetSurface(document, &surface);
        move(401.0f, 500.0f, false);
        XG_CHECK(status().PointerOverUI == 0);
        surface.MaxDistance = 0.0f;
        rig.UI.SetSurface(document, &surface);
        move(400.0f, 500.0f, false);
        XG_CHECK(status().PointerOverUI != 0);

        // What is on the screen comes first.
        uint32_t top = 0;
        const uint32_t screen = rig.Document(UIDocumentFlags::None, -5, &top);
        const uint32_t over = rig.Box(screen, top, UIElementType::Button, 0.0f, 0.0f, 2000.0f, 2000.0f);
        rig.Frame();
        move(400.0f, 500.0f, false);
        XG_CHECK(status().HoverDocument == screen && status().HoverElement == over);
        rig.UI.DestroyDocument(screen);

        const float origin[3] = { -0.5f, 0.0f, 0.0f };
        const float ahead[3] = { 0.0f, 0.0f, 3.0f };
        const float back[3] = { 0.0f, 0.0f, -1.0f };
        const float behind[3] = { -0.5f, 0.0f, 4.0f };
        UIRayHit hit = {};
        XG_CHECK(rig.UI.Raycast(origin, ahead, 3.0f, &hit));
        XG_CHECK(hit.Document == document && hit.Element == button && hit.Distance > 1.99f && hit.Distance < 2.01f && hit.X > 49.0f && hit.X < 51.0f && hit.Y > 49.0f && hit.Y < 51.0f);
        XG_CHECK(!rig.UI.Raycast(origin, ahead, 1.0f, &hit) && !rig.UI.Raycast(origin, back, 0.0f, &hit) && !rig.UI.Raycast(behind, back, 0.0f, &hit));

        rig.UI.SetPointerSource(UIPointerSource::Ray, origin, ahead, true);
        move(999.0f, 1.0f, false);
        XG_CHECK(status().HoverElement == button);
        rig.UI.SetPointerSource(UIPointerSource::Ray, origin, ahead, false);
        move(999.0f, 1.0f, false);
        clicked = false;
        const uint32_t last = rig.UI.TakeEvents(Module, events, 16);
        for (uint32_t i = 0; i < last; ++i)
            clicked |= events[i].Type == UIEventType::Click && events[i].Element == button;
        XG_CHECK(clicked);

        // Seen from behind, once it shows there: what is on its left is on the right.
        UIDocumentDesc desc = {};
        desc.Size = sizeof(desc);
        desc.Flags = Both(UIDocumentFlags::World, UIDocumentFlags::DoubleSided);
        rig.UI.SetDocument(document, &desc);
        XG_CHECK(rig.UI.Raycast(behind, back, 0.0f, &hit) && hit.X > 49.0f && hit.X < 51.0f);
        // Turned to whoever looks.
        desc.Flags = Both(UIDocumentFlags::World, UIDocumentFlags::FaceCamera);
        rig.UI.SetDocument(document, &desc);
        const float side[3] = { -4.0f, 0.0f, 2.0f };
        const float right[3] = { 1.0f, 0.0f, 0.0f };
        XG_CHECK(rig.UI.Raycast(side, right, 0.0f, &hit) && hit.X > 99.0f && hit.X < 101.0f && hit.Distance > 3.99f && hit.Distance < 4.01f);
        rig.UI.SetSceneQuery(nullptr);
    }

    void TestStylesAndAnimation()
    {
        Rig rig;
        uint32_t root = 0;
        const uint32_t document = rig.Document(UIDocumentFlags::None, 0, &root);
        const uint32_t button = rig.Box(document, root, UIElementType::Button, 100, 100, 200, 100);
        const uint32_t style = rig.UI.CreateStyle(Module);
        const float half = 0.5f, full = 0.8f;
        rig.UI.SetStyleValue(style, UIState::Normal, UIProperty::Opacity, &half);
        rig.UI.SetStyleValue(style, UIState::Hover, UIProperty::Opacity, &full);
        rig.UI.SetStyleTransition(style, UIState::Hover, 0.2f, 0.0f, 0);
        rig.UI.SetElementStyle(document, button, style);
        rig.Frame();
        float value[4] = {};
        rig.UI.GetValue(document, button, UIProperty::Opacity, value);
        XG_CHECK_NEAR(value[0], 0.5, 0.001);
        rig.Mouse(260, 200);
        rig.Frame(0.05f);
        rig.UI.GetValue(document, button, UIProperty::Opacity, value);
        XG_VERIFY("a transition is between its ends", value[0] > 0.5f && value[0] < 0.8f);
        for (int i = 0; i < 20; ++i)
            rig.Frame(0.02f);
        rig.UI.GetValue(document, button, UIProperty::Opacity, value);
        XG_CHECK_NEAR(value[0], 0.8, 0.001);
        rig.Set(document, button, UIProperty::Opacity, 0.2f, 0, 0, 0, UIState::Hover);
        for (int i = 0; i < 20; ++i)
            rig.Frame(0.02f);
        rig.UI.GetValue(document, button, UIProperty::Opacity, value);
        XG_VERIFY("the element's own state value wins over its style", value[0] < 0.21f);
        const float to = 100.0f;
        rig.UI.Animate(document, button, UIProperty::OffsetX, &to, 0.1f, 0.0f, 0, true);
        rig.Frame(0.05f);
        rig.UI.GetValue(document, button, UIProperty::OffsetX, value);
        XG_CHECK(value[0] > 1.0f && value[0] < 99.0f);
        rig.Frame(0.1f);
        rig.Frame(0.1f);
        rig.UI.GetValue(document, button, UIProperty::OffsetX, value);
        XG_CHECK_NEAR(value[0], 100, 0.01);
        XG_CHECK(rig.Count(UIEventType::AnimationEnd, button) == 1);
        rig.UI.DestroyStyle(style);
        rig.Frame();
        rig.UI.ReleaseModule(Module);
        XG_CHECK(rig.Status().Documents == 0);
    }

    void Run()
    {
        TestCanvas();
        TestFlow();
        TestScale();
        TestPointer();
        TestFocusAndScreens();
        TestControls();
        TestScrollAndList();
        TestStylesAndAnimation();
        TestWorld();
    }

    const verify::VerifyGroup _group("ui", &Run);
}
