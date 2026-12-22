#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SonnyWave
{
    // Files below a selected parent are never recursively removed. Only the
    // two application-owned children of the verified area can participate.
    internal static class ProfileFiles
    {
        static readonly HashSet<string> Keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3",".wav",".flac",".aac",".wma",".m4a",".aif",".aiff",".ape",".alac",".ogg",".opus",
            ".dsf",".dff",".ncm",".mgg",".qmc",".lrc",".m3u",".m3u8",".zip",".7z",".rar",".backup",
            ".mka",".mp4",".m4b",".mpc",".ac3",".dts",".amr",".aifc",".mid",".midi",".wv",".cue",".pls"
        };

        internal static IEnumerable<string> Browser(ProfileStorage location)
        {
            var profile = Path.Combine(location.Web,"EBWebView");
            if (!LocalFolders.Plain(profile,true)) throw new IOException("网页目录包含链接或无法读取。");
            if (!Directory.Exists(profile)) yield break;
            var stack = new Stack<string>();
            stack.Push(profile);
            while (stack.Count != 0)
            {
                var path = stack.Pop();
                if (!LocalFolders.Plain(path)) throw new IOException();
                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("网页资料中有链接，已停止。");
                    if (item is DirectoryInfo) stack.Push(item.FullName);
                    else if (!Keep.Contains(item.Extension)) yield return item.FullName;
                }
            }
        }

        internal static IEnumerable<string> Covers(ProfileStorage location)
        {
            if (!LocalFolders.Plain(location.Covers,true)) throw new IOException();
            if (!Directory.Exists(location.Covers)) yield break;
            foreach (var file in new DirectoryInfo(location.Covers).EnumerateFiles("*.cover"))
                if ((file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    Regex.IsMatch(file.Name, @"\A[0-9a-fA-F]{64}\.cover\z")) yield return file.FullName;
        }

        internal static void Empty(string folder)
        {
            if (Directory.Exists(folder) && LocalFolders.Plain(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder,false);
        }

        internal static void Prune(ProfileStorage location)
        {
            if (!location.Owned()) return;
            var browser = Path.Combine(location.Web,"EBWebView");
            if (Directory.Exists(browser) && LocalFolders.Plain(browser))
            {
                var stack = new Stack<string>();
                var folders = new Stack<string>();
                stack.Push(browser);
                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    if (!LocalFolders.Plain(current)) continue;
                    folders.Push(current);
                    foreach (var dir in Directory.EnumerateDirectories(current)) stack.Push(dir);
                }
                foreach (var dir in folders) Empty(dir);
            }
            Empty(location.Web);
            Empty(location.Covers);
            if (location.Custom) location.RemoveIfEmpty();
            else Empty(location.Area);
        }
    }
}
