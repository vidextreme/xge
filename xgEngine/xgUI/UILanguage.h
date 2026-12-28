// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once

// What a text's language asks for, apart from the letters' shapes: which way it runs, where a caret may stand and where words end.
namespace xg::ui
{
    struct Characters
    {
        std::vector<uint32_t> Codes;
        // Where each one starts, and the end of the text.
        std::vector<uint32_t> Bytes;
    };

    Characters Decode(std::string_view text);

    // Which way each character of a paragraph runs (odd = right to left); returns which way the paragraph itself does.
    bool ParagraphLevels(const uint32_t* codes, size_t count, bool documentRightToLeft, uint8_t* levels);

    // Characters without a picture of their own that only steer the ones around them.
    bool IsInvisible(uint32_t code);

    // Past the letter at an index, with the marks and joined letters that belong to it.
    size_t LetterEnd(const uint32_t* codes, size_t count, size_t at);
    size_t NextLetter(std::string_view text, size_t at);
    size_t PreviousLetter(std::string_view text, size_t at);
    // How many letters start from one byte up to another.
    size_t CountLetters(std::string_view text, size_t from, size_t to);

    size_t WordBefore(std::string_view text, size_t at);
    size_t WordAfter(std::string_view text, size_t at);

    // 1 after each Thai word that another one follows: Thai has no spaces between them.
    void ThaiBreaks(const uint32_t* codes, size_t count, std::vector<uint8_t>& after);
}
