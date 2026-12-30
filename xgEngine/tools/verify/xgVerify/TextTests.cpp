// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests text in Arabic, Hebrew, Thai and Hindi with the fonts of the sample game: joined letters, direction, line breaks,
// where a caret stands and typing.

#include <cstring>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <memory>
#include <random>
#include <string>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "../../../xgUI/UILanguage.h"
#include "../../../xgUI/UISystemFactory.h"
#include "../../../xgUI/UIText.h"
#include "xgChunkFile.h"
#include "xgEvent.h"

using namespace xg;
using namespace xg::ui;
using verify::SceneRig;

namespace
{
    const char* const Files[] = { "NotoSansArabic", "NotoSansHebrew", "NotoSansThai", "NotoSansDevanagari" };
    constexpr ResourceGUID DefaultFont = { 0xe0f0000000000000ull, 0x0000000000000f01ull };

    ResourceGUID FontGUID(size_t index) { return { 0x3333, index + 1 }; }

    std::filesystem::path FindRoot()
    {
        for (std::filesystem::path at = std::filesystem::current_path();; at = at.parent_path())
        {
            if (std::filesystem::exists(at / "samples/SampleGame/Assets/Fonts"))
                return at;
            if (at == at.parent_path())
                return {};
        }
    }

    void Append(std::vector<char>& data, const void* bytes, size_t size)
    {
        const auto* from = static_cast<const char*>(bytes);
        data.insert(data.end(), from, from + size);
    }

    void AppendChunk(std::vector<char>& data, uint32_t tag, const std::vector<char>& body)
    {
        const uint64_t padded = (body.size() + 7u) & ~7ull;
        const ChunkHeader header = { tag, 0, padded, 0 };
        Append(data, &header, sizeof(header));
        Append(data, body.data(), body.size());
        data.resize(data.size() + static_cast<size_t>(padded) - body.size());
    }

    bool WriteFont(const std::filesystem::path& source, const std::filesystem::path& folder, const ResourceGUID& guid)
    {
        std::ifstream input(source, std::ios::binary);
        const std::vector<char> font((std::istreambuf_iterator<char>(input)), std::istreambuf_iterator<char>());
        if (font.empty())
            return false;
        std::vector<char> header(24);
        header[0] = 1;
        std::vector<char> item;
        const ResourceGUID id = { 9, 9 };
        Append(item, &id, sizeof(id));
        AppendChunk(item, MakeChunkTag('F', 'N', 'H', 'D'), header);
        AppendChunk(item, MakeChunkTag('F', 'N', 'T', 'F'), font);
        std::vector<char> file;
        const ChunkFileHeader head = { ChunkFileMagic, ChunkFileVersion, MakeChunkTag('X', 'D', 'E', ' '), 0, guid };
        Append(file, &head, sizeof(head));
        AppendChunk(file, ChunkTagItem, item);
        const ResourceID resource = { guid, {} };
        char name[ResourceIDTextCapacity] = {};
        FormatResourceID(&resource, name, ResourceIDTextCapacity);
        std::ofstream(folder / (std::string(name) + ".xdz"), std::ios::binary).write(file.data(), static_cast<std::streamsize>(file.size()));
        return true;
    }

    struct Fonts
    {
        SceneRig Rig{};
        ResourceSystem* Resources = nullptr;
        uint32_t Source = 0;
        std::vector<ResourceGUID> Fallbacks;
        TextSystem Text;
        TextStyle Style;
        bool Ready = false;

        Fonts()
        {
            Resources = Rig.Get<ResourceSystem>();
            const std::filesystem::path root = FindRoot();
            const std::filesystem::path folder = std::filesystem::temp_directory_path() / "xgVerify.fonts";
            std::filesystem::create_directories(folder);
            Ready = !root.empty() && Resources && WriteFont(root / "gameroot/engine/assets/fonts/default.ttf", folder, DefaultFont);
            for (size_t i = 0; i < std::size(Files); ++i)
            {
                Ready = Ready && WriteFont(root / "samples/SampleGame/Assets/Fonts" / (std::string(Files[i]) + ".ttf"), folder, FontGUID(i));
                Fallbacks.push_back(FontGUID(i));
            }
            if (Resources)
                Source = Resources->AddDirectorySource(Rig.ModuleId(), folder.string().c_str());
            Text.SetResources(Resources);
            Text.SetFallbacks(Fallbacks.data(), static_cast<uint32_t>(Fallbacks.size()));
            Style.Size = 100.0f;
        }

        ~Fonts() { Resources->RemoveSource(Rig.ModuleId(), Source); }

        ShapedText Shape(std::string_view text)
        {
            ShapedText shaped;
            Text.Shape(text, Style, shaped);
            return shaped;
        }

        std::vector<TextLine> Lines(const ShapedText& shaped, float width, uint32_t most = 0, bool dots = false)
        {
            std::vector<TextLine> lines;
            Text.BreakLines(shaped, Style, width, width >= 0.0f, most, dots, lines);
            return lines;
        }

        std::vector<TextCluster> Clusters(const ShapedText& shaped)
        {
            std::vector<TextCluster> clusters;
            TextSystem::Clusters(shaped, Lines(shaped, -1.0f)[0], Style, clusters);
            return clusters;
        }
    };

    // The clusters' text from left to right.
    std::string Seen(std::string_view text, const std::vector<TextCluster>& clusters)
    {
        std::string seen;
        for (const TextCluster& cluster : clusters)
            seen += text.substr(cluster.Start, cluster.End - cluster.Start);
        return seen;
    }

    std::string Reversed(std::string_view text)
    {
        std::string result;
        for (size_t at = text.size(); at > 0;)
        {
            const size_t before = PreviousCharacter(text, at);
            result += text.substr(before, at - before);
            at = before;
        }
        return result;
    }

    void TestShapes(Fonts& fonts)
    {
        const std::string salam = "\u0633\u0644\u0627\u0645";
        const ShapedText word = fonts.Shape(salam);
        const ShapedText alone = fonts.Shape("\u0633");
        XG_CHECK(!word.Glyphs.empty() && word.Glyphs[0].Glyph != 0);
        XG_VERIFY("an Arabic letter takes another shape in a word", word.Glyphs[0].Glyph != alone.Glyphs[0].Glyph);
        const std::vector<TextCluster> arabic = fonts.Clusters(word);
        XG_VERIFY("Arabic starts at the right", arabic.back().Start == 0 && arabic.back().RightToLeft && arabic.front().End == salam.size());
        fonts.Style.Spacing = 10.0f;
        XG_VERIFY("letter spacing leaves joined letters together", fonts.Lines(fonts.Shape(salam), -1.0f)[0].Width == fonts.Lines(word, -1.0f)[0].Width);
        fonts.Style.Spacing = 0.0f;

        const ShapedText hindi = fonts.Shape("\u0915\u093F");
        const ShapedText ka = fonts.Shape("\u0915");
        XG_VERIFY("the Hindi vowel sign i stands before its letter", hindi.Glyphs.size() == 2 && hindi.Glyphs[1].Glyph == ka.Glyphs[0].Glyph
            && hindi.Glyphs[0].Cluster == hindi.Glyphs[1].Cluster && hindi.Glyphs[0].Length == 6);
        XG_VERIFY("Hindi letters join", fonts.Shape("\u0915\u094D\u0937").Glyphs.size() < 3);

        const ShapedText thai = fonts.Shape("\u0E17\u0E35\u0E48");
        XG_CHECK(thai.Glyphs.size() == 3 && thai.Glyphs[1].Advance == 0.0f && thai.Glyphs[2].Advance == 0.0f);
        XG_CHECK(fonts.Clusters(thai).size() == 1);

        for (const char* text : { "\u0633\u0644\u0627\u0645", "\u05E9\u05DC\u05D5\u05DD", "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35", "\u0928\u092E\u0938\u094D\u0924\u0947" })
            for (const ShapedGlyph& glyph : fonts.Shape(text).Glyphs)
                XG_CHECK(glyph.Glyph != 0);
    }

    void TestWeights(Fonts& fonts)
    {
        const ShapedText regular = fonts.Shape("\u05E9\u05DC");
        fonts.Style.Bold = true;
        const ShapedText bold = fonts.Shape("\u05E9\u05DC");
        fonts.Style.Bold = false;
        XG_VERIFY("bold takes the bold weight of a variable font", bold.Glyphs[0].Font != regular.Glyphs[0].Font && bold.Glyphs[0].Glyph == regular.Glyphs[0].Glyph
            && bold.Glyphs[0].Advance > regular.Glyphs[0].Advance);
        AtlasGlyph thin;
        AtlasGlyph thick;
        const std::string vav = "\u05D5";
        const ShapedText stem = fonts.Shape(vav);
        fonts.Style.Bold = true;
        const ShapedText heavy = fonts.Shape(vav);
        fonts.Style.Bold = false;
        XG_CHECK(fonts.Text.GetGlyph(stem.Glyphs[0].Font, stem.Glyphs[0].Glyph, false, 200.0f, 0, thin));
        XG_CHECK(fonts.Text.GetGlyph(heavy.Glyphs[0].Font, heavy.Glyphs[0].Glyph, true, 200.0f, 0, thick));
        XG_VERIFY("regular isn't the font's thin default, and bold is wider", thin.Width > 15.0f && thick.Width > thin.Width + 5.0f);
    }

    // A font file that changed is read again, and its letters keep their size.
    void TestReload(Fonts& fonts)
    {
        const ShapedText shaped = fonts.Shape("\u05E9");
        const ShapedGlyph letter = shaped.Glyphs[0];
        AtlasGlyph field;
        AtlasGlyph picture;
        AtlasGlyph fieldAgain;
        AtlasGlyph pictureAgain;
        XG_CHECK(fonts.Text.GetDistanceGlyph(letter.Font, letter.Glyph, false, field));
        fonts.Text.Invalidate(FontGUID(1));
        const bool hasField = fonts.Text.GetDistanceGlyph(letter.Font, letter.Glyph, false, fieldAgain);
        XG_VERIFY("distance fields keep their size when a font is read again", hasField && fieldAgain.Width == field.Width && fieldAgain.Height == field.Height);
        XG_CHECK(fonts.Text.GetGlyph(letter.Font, letter.Glyph, false, 40.0f, 0, picture));
        fonts.Text.Invalidate(FontGUID(1));
        const bool hasPicture = fonts.Text.GetGlyph(letter.Font, letter.Glyph, false, 40.0f, 0, pictureAgain);
        XG_VERIFY("pictures of letters keep their size when a font is read again", hasPicture && pictureAgain.Width == picture.Width && pictureAgain.Height == picture.Height);
    }

    void TestDirection(Fonts& fonts)
    {
        const std::string shalom = "\u05E9\u05DC\u05D5\u05DD";
        const std::string mixed = "abc " + shalom + " 123";
        XG_VERIFY("a number after Hebrew stands to its left", Seen(mixed, fonts.Clusters(fonts.Shape(mixed))) == "abc 123 " + Reversed(shalom));
        const std::string first = shalom + " abc";
        XG_VERIFY("text that starts in Hebrew runs from the right", Seen(first, fonts.Clusters(fonts.Shape(first))) == "abc " + Reversed(shalom));
        XG_CHECK(Seen("50%", fonts.Clusters(fonts.Shape("50%"))) == "50%");
        fonts.Style.RightToLeft = true;
        XG_VERIFY("English in a mirrored document still reads from the left", Seen("Hello!", fonts.Clusters(fonts.Shape("Hello!"))) == "Hello!");
        XG_VERIFY("Hebrew anywhere turns it around", Seen(mixed, fonts.Clusters(fonts.Shape(mixed))) == "123 " + Reversed(shalom) + " abc");
        fonts.Style.RightToLeft = false;

        const ShapedText lines = fonts.Shape("abc\n" + shalom);
        const std::vector<TextLine> both = fonts.Lines(lines, -1.0f);
        XG_VERIFY("each line has its own direction", both.size() == 2 && !both[0].RightToLeft && both[1].RightToLeft);

        const ShapedText sentence = fonts.Shape(shalom + " " + shalom + " " + shalom);
        const float word = fonts.Lines(fonts.Shape(shalom), -1.0f)[0].Width;
        const std::vector<TextLine> broken = fonts.Lines(sentence, word * 1.5f);
        XG_CHECK(broken.size() == 3);
        std::vector<PlacedGlyph> placed;
        TextSystem::Place(sentence, broken[0], fonts.Style, placed);
        XG_VERIFY("the space at a line's end hangs out on the left", placed[0].X < -1.0f && sentence.Glyphs[placed[0].Index].Space);
        XG_CHECK_NEAR(placed[1].X, 0.0, 0.01);
        const std::vector<TextLine> cut = fonts.Lines(sentence, word * 1.5f, 1, true);
        TextSystem::Place(sentence, cut[0], fonts.Style, placed);
        XG_VERIFY("the dots of a cut line go to the left", cut[0].Ellipsis && cut[0].Dots > 0.0f && std::abs(placed[0].X - cut[0].Dots) < 0.01f);
        XG_CHECK(cut[0].Width <= word * 1.5f + 0.01f && !sentence.Glyphs[cut[0].First + cut[0].Count - 1].Space);
    }

    std::string ThaiWords(std::string_view text)
    {
        const Characters characters = Decode(text);
        std::vector<uint8_t> after;
        ThaiBreaks(characters.Codes.data(), characters.Codes.size(), after);
        std::string result;
        for (size_t i = 0; i < characters.Codes.size(); ++i)
        {
            result += text.substr(characters.Bytes[i], characters.Bytes[i + 1] - characters.Bytes[i]);
            if (after[i])
                result += '|';
        }
        return result;
    }

    void TestBreaks(Fonts& fonts)
    {
        const std::string thai = "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22\u0E07\u0E48\u0E32\u0E22\u0E21\u0E32\u0E01";
        XG_VERIFY("Thai words are found", ThaiWords(thai) == "\u0E20\u0E32\u0E29\u0E32|\u0E44\u0E17\u0E22|\u0E07\u0E48\u0E32\u0E22|\u0E21\u0E32\u0E01"
            || ThaiWords(thai) == "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22|\u0E07\u0E48\u0E32\u0E22|\u0E21\u0E32\u0E01");
        XG_VERIFY("a name no list knows stays whole", ThaiWords("\u0E0B\u0E0C\u0E0F") == "\u0E0B\u0E0C\u0E0F");
        const ShapedText shaped = fonts.Shape(thai);
        const float all = fonts.Lines(shaped, -1.0f)[0].Width;
        const std::vector<TextLine> lines = fonts.Lines(shaped, all * 0.6f);
        XG_CHECK(lines.size() >= 2);
        for (size_t i = 1; i < lines.size(); ++i)
            XG_VERIFY("a Thai line starts with a word", shaped.Glyphs[lines[i].First - 1].Break);
        const ShapedText marks = fonts.Shape("\u0E17\u0E35\u0E48\u0E17\u0E35\u0E48");
        for (const TextLine& line : fonts.Lines(marks, 1.0f))
            XG_VERIFY("a line never starts with a mark", marks.Glyphs[line.First].Advance > 0.0f);
    }

    void TestLetters()
    {
        const std::string hindi = "\u0915\u094D\u0937\u093F\u0915";
        XG_CHECK(NextLetter(hindi, 0) == 12 && NextLetter(hindi, 12) == 15 && PreviousLetter(hindi, 15) == 12 && PreviousLetter(hindi, 12) == 0);
        const std::string thai = "\u0E17\u0E35\u0E48\u0E1A\u0E49\u0E32\u0E19";
        XG_CHECK(NextLetter(thai, 0) == 9 && CountLetters(thai, 0, thai.size()) == 4);
        XG_VERIFY("a jump by word stops between Thai words", WordAfter(thai, 0) == 9 && WordBefore(thai, thai.size()) == 9);
        XG_CHECK(WordAfter("one two", 0) == 4 && WordBefore("one two", 7) == 4);
        XG_CHECK(NextLetter("ab", 0) == 1 && NextLetter("ab", 2) == 2 && PreviousLetter("ab", 0) == 0);
        const std::string family = "\U0001F468\u200D\U0001F469x";
        XG_CHECK(NextLetter(family, 0) == 11);
    }

    void TestAnything(Fonts& fonts)
    {
        const char* const parts[] = { "a", "fi", " ", "  ", "\n", "\t", "\r", "-", "12", "(", ")", "\u0633\u0644\u0627", "\u0645\u064E", "\u05E9\u05DC", "\u0E17\u0E35\u0E48", "\u0E33",
            "\u0E40", "\u0915\u094D", "\u0937\u093F", "\u093F", "\u200B", "\u200D", "\u202E", "\u2067", "\u2069", "\u0301", "\u2029", "\xFF", "\xE0\xB8", "\u6F22", "\U0001F468", "\x01" };
        std::mt19937 random(7);
        std::vector<PlacedGlyph> placed;
        for (int round = 0; round < 1500; ++round)
        {
            std::string text;
            for (uint32_t i = random() % 12; i > 0; --i)
                text += parts[random() % std::size(parts)];
            fonts.Style.RightToLeft = random() % 2 != 0;
            fonts.Style.Spacing = random() % 2 != 0 ? 3.0f : 0.0f;
            const ShapedText shaped = fonts.Shape(text);
            size_t end = 0;
            bool whole = true;
            for (size_t i = 0; i < shaped.Glyphs.size(); ++i)
            {
                const ShapedGlyph& glyph = shaped.Glyphs[i];
                whole = whole && (glyph.Cluster == end || (i > 0 && glyph.Cluster == shaped.Glyphs[i - 1].Cluster));
                end = glyph.Cluster + glyph.Length;
            }
            const float width = static_cast<float>(random() % 400);
            uint32_t count = 0;
            float most = 0.0f;
            for (const TextLine& line : fonts.Lines(shaped, width))
            {
                TextSystem::Place(shaped, line, fonts.Style, placed);
                std::vector<bool> seen(line.Count);
                float sum = 0.0f;
                for (const PlacedGlyph& at : placed)
                {
                    whole = whole && at.Index >= line.First && at.Index < line.First + line.Count && !seen[at.Index - line.First];
                    if (whole)
                        seen[at.Index - line.First] = true;
                    sum += TextSystem::GlyphWidth(shaped.Glyphs[at.Index], fonts.Style);
                }
                whole = whole && placed.size() == line.Count;
                most = (std::max)(most, std::abs(sum - line.Width - line.Hang));
                count += line.Count;
            }
            for (const ShapedGlyph& glyph : shaped.Glyphs)
                count += glyph.NewLine ? 1 : 0;
            if (!XG_VERIFY("every letter is shown once", whole && end == text.size() && count == shaped.Glyphs.size() && most < 0.1f))
            {
                printf("     round %d: end %zu of %zu, %u of %zu glyphs, off by %.3f\n", round, end, text.size(), count, shaped.Glyphs.size(), most);
                break;
            }
            for (const TextLine& line : fonts.Lines(shaped, width, 2, true))
                if (!XG_CHECK(line.First + line.Count <= shaped.Glyphs.size()))
                    break;
        }
        fonts.Style.RightToLeft = false;
        fonts.Style.Spacing = 0.0f;
    }

    void TestTyping(Fonts& fonts)
    {
        const uint32_t module = 1;
        const std::unique_ptr<UISystem> ui(static_cast<UISystem*>(NewUISystem(fonts.Resources, module)));
        ui->SetGameViewRect(7, 0.0f, 0.0f, 1920.0f, 1080.0f);
        ui->SetInputActive(true);
        ui->SetFallbackFonts(fonts.Fallbacks.data(), static_cast<uint32_t>(fonts.Fallbacks.size()));
        UIDocumentDesc desc = {};
        desc.Size = sizeof(desc);
        desc.Flags = UIDocumentFlags::RightToLeft;
        const uint32_t document = ui->CreateDocument(module, &desc);
        const uint32_t root = ui->CreateElement(document, 0, UIElementType::Canvas, 0);
        const uint32_t input = ui->CreateElement(document, root, UIElementType::Input, 0);
        const auto set = [&](uint32_t element, UIProperty property, float value)
        {
            const float values[4] = { value };
            ui->SetValue(document, element, UIState::Normal, property, values);
        };
        set(root, UIProperty::WidthMode, static_cast<float>(UISize::Fill));
        set(root, UIProperty::HeightMode, static_cast<float>(UISize::Fill));
        set(input, UIProperty::Width, 600.0f);
        set(input, UIProperty::Height, 60.0f);
        const auto send = [&](const std::vector<xgEvent>& events)
        {
            ui->UpdateInput(nullptr, nullptr, events.data(), static_cast<int32_t>(events.size()), 0.016f);
            ui->Update(nullptr, 0.016f, 0.016f);
        };
        const auto key = [&](xgKey code)
        {
            xgEvent down = {};
            down.Type = xgEventType::KeyDown;
            down.Key.Code = code;
            xgEvent up = down;
            up.Type = xgEventType::KeyUp;
            send({ down, up });
        };
        const auto press = [&](int x)
        {
            xgEvent move = {};
            move.Type = xgEventType::MouseMove;
            move.MouseMove.X = x;
            move.MouseMove.Y = 30;
            xgEvent down = {};
            down.Type = xgEventType::MouseButtonDown;
            down.MouseButton.Button = xgMouseButton::Left;
            xgEvent up = down;
            up.Type = xgEventType::MouseButtonUp;
            send({ move, down });
            send({ up });
        };
        const auto text = [&]
        {
            char now[256] = {};
            ui->GetText(document, input, UIProperty::Text, now, sizeof(now));
            return std::string(now);
        };
        const auto type = [&](const char* typed)
        {
            ui->SendText(document, typed);
            ui->Update(nullptr, 0.016f, 0.016f);
        };
        ui->Update(nullptr, 0.016f, 0.016f);
        ui->SetFocus(document, input);
        send({});
        UIElementInfo info = {};
        info.Size = sizeof(info);
        ui->GetElementInfo(document, input, &info);
        const int left = static_cast<int>(info.X);
        const int right = static_cast<int>(info.X + info.Width);

        type("\u05D0\u05D1\u05D2");
        key(xgKey::Right);
        type("-");
        XG_VERIFY("the right arrow goes back in Hebrew", text() == "\u05D0\u05D1-\u05D2");
        key(xgKey::Left);
        type("!");
        XG_VERIFY("the left arrow goes on", text() == "\u05D0\u05D1-\u05D2!");
        press(right - 1);
        type("1");
        XG_VERIFY("a press at the right end is before the first letter", text() == "1\u05D0\u05D1-\u05D2!");
        press(left + 1);
        type("2");
        XG_VERIFY("a press at the left end is after the last", text() == "1\u05D0\u05D1-\u05D2!2");

        ui->SetText(document, input, UIState::Normal, UIProperty::Text, "");
        ui->Update(nullptr, 0.016f, 0.016f);
        type("\u0915\u094D\u0937\u093F");
        key(xgKey::Backspace);
        XG_VERIFY("Backspace takes one Hindi sign", text() == "\u0915\u094D\u0937");
        key(xgKey::Left);
        key(xgKey::Delete);
        XG_VERIFY("Delete takes a whole joined letter", text().empty());
        type("\u0E17\u0E35\u0E48");
        key(xgKey::Backspace);
        XG_CHECK(text() == "\u0E17\u0E35");
    }

    void Run()
    {
        Fonts fonts;
        if (!XG_VERIFY("the fonts are there", fonts.Ready))
            return;
        TestShapes(fonts);
        TestWeights(fonts);
        TestReload(fonts);
        TestDirection(fonts);
        TestBreaks(fonts);
        TestLetters();
        TestAnything(fonts);
        TestTyping(fonts);
    }

    const verify::VerifyGroup _group("text", &Run);
}
