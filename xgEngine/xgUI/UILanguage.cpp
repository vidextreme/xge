// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UILanguage.h"
#include <SheenBidi/SheenBidi.h>
#include "UIText.h"

namespace xg::ui
{
    namespace
    {
        constexpr uint8_t PackedThaiWords[] = {
#include "thaidict.inc"
        };

        constexpr uint32_t ThaiFirst = 0x0E00;

        class ThaiWords
        {
        public:
            ThaiWords()
            {
                std::string word;
                for (size_t at = 0; at < sizeof(PackedThaiWords);)
                {
                    word.resize(PackedThaiWords[at++]);
                    uint8_t letter = 0;
                    do
                    {
                        letter = PackedThaiWords[at++];
                        word += static_cast<char>(letter & 0x7F);
                    } while ((letter & 0x80) == 0);
                    _starts.push_back(static_cast<uint32_t>(_letters.size()));
                    _letters += word;
                }
                _starts.push_back(static_cast<uint32_t>(_letters.size()));
            }

            // Calls found with the length of each word the letters start with.
            template <typename Found>
            void Match(std::string_view letters, Found&& found) const
            {
                size_t first = 0;
                size_t last = _starts.size() - 1;
                for (size_t depth = 0; depth < letters.size() && first < last; ++depth)
                {
                    const int wanted = static_cast<uint8_t>(letters[depth]);
                    first = Bound(first, last, depth, wanted);
                    last = Bound(first, last, depth, wanted + 1);
                    if (first < last && Length(first) == depth + 1)
                        found(depth + 1);
                }
            }

        private:
            size_t Length(size_t word) const { return _starts[word + 1] - _starts[word]; }

            size_t Bound(size_t first, size_t last, size_t depth, int letter) const
            {
                while (first < last)
                {
                    const size_t middle = (first + last) / 2;
                    const int at = depth < Length(middle) ? static_cast<uint8_t>(_letters[_starts[middle] + depth]) : -1;
                    if (at < letter)
                        first = middle + 1;
                    else
                        last = middle;
                }
                return first;
            }

            std::string _letters;
            std::vector<uint32_t> _starts;
        };

        bool IsThaiLetter(uint32_t c) { return (c >= 0x0E01 && c <= 0x0E3A) || (c >= 0x0E40 && c <= 0x0E4E); }
        bool StartsNoThaiWord(uint32_t c) { return c == 0x0E2F || (c >= 0x0E30 && c <= 0x0E3A) || (c >= 0x0E45 && c <= 0x0E4E); }
        bool EndsNoThaiWord(uint32_t c) { return c >= 0x0E40 && c <= 0x0E44; }

        void BreakThai(const uint32_t* codes, size_t count, uint8_t* after)
        {
            static const ThaiWords _words;
            constexpr uint32_t Never = UINT32_MAX;
            constexpr uint32_t Unknown = 1000;
            struct Step
            {
                uint32_t Cost = Never;
                uint32_t From = 0;
                bool Known = false;
            };
            std::string letters(count, '\0');
            for (size_t i = 0; i < count; ++i)
                letters[i] = static_cast<char>(codes[i] - ThaiFirst);
            const auto stands = [&](size_t at) { return at == 0 || at == count || (!StartsNoThaiWord(codes[at]) && !EndsNoThaiWord(codes[at - 1])); };
            std::vector<Step> steps(count + 1);
            steps[0].Cost = 0;
            for (size_t at = 0; at < count; ++at)
            {
                if (steps[at].Cost == Never)
                    continue;
                const auto reach = [&](size_t end, uint32_t cost, bool known)
                {
                    if (steps[at].Cost + cost < steps[end].Cost)
                        steps[end] = { steps[at].Cost + cost, static_cast<uint32_t>(at), known };
                };
                _words.Match(std::string_view(letters).substr(at), [&](size_t length)
                    {
                        if (stands(at + length))
                            reach(at + length, 1, true);
                    });
                size_t end = at + 1;
                while (!stands(end))
                    ++end;
                reach(end, Unknown, false);
            }
            for (size_t at = count; at > 0;)
            {
                const Step& step = steps[at];
                const size_t from = step.From;
                if (from > 0 && (step.Known || steps[from].Known))
                    after[from - 1] = 1;
                at = from;
            }
        }

        bool IsVirama(uint32_t c)
        {
            return c == 0x094D || c == 0x09CD || c == 0x0A4D || c == 0x0ACD || c == 0x0B4D || c == 0x0C4D || c == 0x0D4D;
        }

        bool IsMark(uint32_t c)
        {
            return c >= 0x0300 && (SBGeneralCategoryIsMark(SBCodepointGetGeneralCategory(c)) || c == 0x0E33 || c == 0x0EB3 || (c >= 0x1F3FB && c <= 0x1F3FF));
        }

        bool IsFlag(uint32_t c) { return c >= 0x1F1E6 && c <= 0x1F1FF; }

        bool IsWord(uint32_t c)
        {
            if (c < 0x80)
                return std::isalnum(static_cast<int>(c)) != 0 || c == '_';
            const SBGeneralCategory category = SBCodepointGetGeneralCategory(c);
            return SBGeneralCategoryIsLetter(category) || SBGeneralCategoryIsMark(category) || SBGeneralCategoryIsNumber(category) || c == 0x200C || c == 0x200D;
        }

        size_t IndexOf(const Characters& characters, size_t byte)
        {
            return static_cast<size_t>(std::lower_bound(characters.Bytes.begin(), characters.Bytes.end(), static_cast<uint32_t>(byte)) - characters.Bytes.begin());
        }
    }

    Characters Decode(std::string_view text)
    {
        Characters result;
        result.Codes.reserve(text.size());
        result.Bytes.reserve(text.size() + 1);
        for (size_t at = 0; at < text.size();)
        {
            result.Bytes.push_back(static_cast<uint32_t>(at));
            result.Codes.push_back(NextCharacter(text, at));
        }
        result.Bytes.push_back(static_cast<uint32_t>(text.size()));
        return result;
    }

    bool ParagraphLevels(const uint32_t* codes, size_t count, bool documentRightToLeft, uint8_t* levels)
    {
        bool left = false;
        bool right = false;
        bool rightFirst = false;
        bool mixed = false;
        for (size_t i = 0; i < count; ++i)
        {
            const SBBidiType type = SBCodepointGetBidiType(codes[i]);
            if (type == SBBidiTypeR || type == SBBidiTypeAL)
            {
                rightFirst |= !left;
                right = true;
            }
            else if (type == SBBidiTypeL)
                left = true;
            mixed |= type == SBBidiTypeAN || (codes[i] >= 0x202A && codes[i] <= 0x202E) || (codes[i] >= 0x2066 && codes[i] <= 0x2069);
        }
        const bool base = documentRightToLeft ? right || !left : rightFirst;
        std::fill(levels, levels + count, static_cast<uint8_t>(base ? 1 : 0));
        if (count == 0 || (!base && !right && !mixed))
            return base;

        const SBCodepointSequence sequence = { SBStringEncodingUTF32, codes, count };
        const SBAlgorithmRef algorithm = SBAlgorithmCreate(&sequence);
        for (size_t at = 0; algorithm && at < count;)
        {
            const SBParagraphRef paragraph = SBAlgorithmCreateParagraph(algorithm, at, count - at, static_cast<SBLevel>(base ? 1 : 0));
            const size_t length = paragraph ? SBParagraphGetLength(paragraph) : 0;
            if (length > 0)
                std::memcpy(levels + at, SBParagraphGetLevelsPtr(paragraph), length);
            if (paragraph)
                SBParagraphRelease(paragraph);
            if (length == 0)
                break;
            at += length;
        }
        if (algorithm)
            SBAlgorithmRelease(algorithm);
        return base;
    }

    bool IsInvisible(uint32_t c)
    {
        return c == 0x00AD || c == 0x061C || (c >= 0x200B && c <= 0x200F) || (c >= 0x202A && c <= 0x202E) || (c >= 0x2060 && c <= 0x206F)
            || (c >= 0xFE00 && c <= 0xFE0F) || c == 0xFEFF;
    }

    size_t LetterEnd(const uint32_t* codes, size_t count, size_t at)
    {
        const uint32_t first = codes[at++];
        if (first < 0x20)
            return at;
        if (IsFlag(first) && at < count && IsFlag(codes[at]))
            return at + 1;
        bool joins = false;
        for (; at < count; ++at)
        {
            const uint32_t c = codes[at];
            if (IsVirama(c))
                joins = true;
            else if (c == 0x200D)
                joins = joins || first >= 0x2190;
            else if (c == 0x200C || (c >= 0xFE00 && c <= 0xFE0F))
                joins = false;
            else if (!IsMark(c))
            {
                const bool picture = first >= 0x2190 && c >= 0x2190;
                if (!joins || !(picture || SBGeneralCategoryIsLetter(SBCodepointGetGeneralCategory(c))))
                    break;
                joins = false;
            }
        }
        return at;
    }

    size_t NextLetter(std::string_view text, size_t at)
    {
        if (at >= text.size())
            return text.size();
        const Characters characters = Decode(text);
        size_t index = 0;
        while (index < characters.Codes.size() && characters.Bytes[index] <= at)
            index = LetterEnd(characters.Codes.data(), characters.Codes.size(), index);
        return characters.Bytes[index];
    }

    size_t PreviousLetter(std::string_view text, size_t at)
    {
        const Characters characters = Decode(text);
        size_t before = 0;
        for (size_t index = 0; index < characters.Codes.size() && characters.Bytes[index] < at;)
        {
            before = characters.Bytes[index];
            index = LetterEnd(characters.Codes.data(), characters.Codes.size(), index);
        }
        return before;
    }

    size_t CountLetters(std::string_view text, size_t from, size_t to)
    {
        to = (std::min)(to, text.size());
        if (from >= to)
            return 0;
        const Characters characters = Decode(text.substr(from, to - from));
        size_t count = 0;
        for (size_t index = 0; index < characters.Codes.size(); ++count)
            index = LetterEnd(characters.Codes.data(), characters.Codes.size(), index);
        return count;
    }

    size_t WordBefore(std::string_view text, size_t at)
    {
        const Characters characters = Decode(text);
        std::vector<uint8_t> breaks;
        ThaiBreaks(characters.Codes.data(), characters.Codes.size(), breaks);
        size_t index = IndexOf(characters, (std::min)(at, text.size()));
        while (index > 0 && !IsWord(characters.Codes[index - 1]))
            --index;
        while (index > 0 && IsWord(characters.Codes[index - 1]))
        {
            --index;
            if (index > 0 && breaks[index - 1])
                break;
        }
        return characters.Bytes[index];
    }

    size_t WordAfter(std::string_view text, size_t at)
    {
        const Characters characters = Decode(text);
        std::vector<uint8_t> breaks;
        ThaiBreaks(characters.Codes.data(), characters.Codes.size(), breaks);
        const size_t count = characters.Codes.size();
        size_t index = IndexOf(characters, (std::min)(at, text.size()));
        while (index < count && IsWord(characters.Codes[index]))
            if (breaks[index++])
                break;
        while (index < count && !IsWord(characters.Codes[index]))
            ++index;
        return characters.Bytes[index];
    }

    void ThaiBreaks(const uint32_t* codes, size_t count, std::vector<uint8_t>& after)
    {
        after.assign(count, 0);
        for (size_t at = 0; at < count;)
        {
            const size_t first = at;
            while (at < count && IsThaiLetter(codes[at]))
                ++at;
            if (at - first > 1)
                BreakThai(codes + first, at - first, after.data() + first);
            if (at == first)
                ++at;
        }
    }
}
