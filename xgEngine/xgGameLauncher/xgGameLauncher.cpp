// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <Windows.h>
#include <algorithm>
#include <string>

// The program of a built Windows game. It needs no DLL of the game, so all of them can be in the bin folder next to it: it
// adds that folder to the ones Windows looks for DLLs in and runs the game from xgGameMain.dll there, in this process. The
// game's icon, version and console setting are written into this file. The CRT is linked in, because the game's copy of the
// Visual C++ runtime is in bin too.
namespace
{
    using RunGame = int (*)(int, char**);

    std::wstring ProgramPath()
    {
        std::wstring path(MAX_PATH, L'\0');
        for (;;)
        {
            const DWORD length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
            if (length < path.size())
            {
                path.resize(length);
                return path;
            }
            path.resize(path.size() * 2);
        }
    }

    int Fail(const std::wstring& name, const std::wstring& file)
    {
        const DWORD error = GetLastError();
        wchar_t* reason = nullptr;
        FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, nullptr, error, 0,
            reinterpret_cast<wchar_t*>(&reason), 0, nullptr);
        const std::wstring text = name + L" can't start, because " + file + L" couldn't be loaded.\n\n" + (reason ? reason : L"") +
            L"\nInstall the game again, with its bin folder next to the program.";
        LocalFree(reason);
        MessageBoxW(nullptr, text.c_str(), name.c_str(), MB_OK | MB_ICONERROR);
        return 1;
    }
}

int main(int argc, char** argv)
{
    const std::wstring program = ProgramPath();
    const size_t slash = program.find_last_of(L'\\');
    const std::wstring bin = program.substr(0, slash + 1) + L"bin";
    const std::wstring file = bin + L"\\xgGameMain.dll";
    std::wstring name = program.substr(slash + 1);
    name.resize((std::min)(name.find_last_of(L'.'), name.size()));

    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    AddDllDirectory(bin.c_str());
    const HMODULE game = LoadLibraryExW(file.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    const RunGame run = game ? reinterpret_cast<RunGame>(GetProcAddress(game, "XG_RunGame")) : nullptr;
    return run ? run(argc, argv) : Fail(name, file);
}
