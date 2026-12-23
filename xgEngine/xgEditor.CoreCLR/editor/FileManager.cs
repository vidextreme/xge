// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using System.Diagnostics;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Shows files and folders in the system's file manager, and web pages in its browser.
    internal static class FileManager
    {
        public static string MenuLabel => OperatingSystem.IsWindows() ? "Reveal in Explorer" : OperatingSystem.IsMacOS() ? "Reveal in Finder" : "Show in Files";

        // Opens the folder that holds path; on Windows path is also selected in it.
        public static void Reveal(string path)
        {
            if (OperatingSystem.IsWindows())
                Start(path, new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
            else
                OpenFolder(Path.GetDirectoryName(path) ?? path);
        }

        public static void OpenFolder(string folder)
        {
            if (!Directory.Exists(folder))
                Debug.LogError($"[Editor] Could not show {folder}: the folder doesn't exist");
            else
                Start(folder, OperatingSystem.IsWindows() ? new ProcessStartInfo("explorer.exe", $"\"{folder}\"") : new ProcessStartInfo(folder) { UseShellExecute = true });
        }

        public static void OpenLink(string url) => Start(url, new ProcessStartInfo(url) { UseShellExecute = true });

        private static void Start(string path, ProcessStartInfo info)
        {
            try
            {
                Process.Start(info)?.Dispose();
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                Debug.LogError($"[Editor] Could not show {path}: {e.Message}");
            }
        }
    }
}
