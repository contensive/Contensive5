
using System;
using System.IO;

namespace Contensive.CLI.Controllers {
    /// <summary>
    /// Decide if the permissions of a folder can be limited without locking out something else.
    /// No Contensive dependencies, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class SiteFolderPath {
        //
        /// <summary>
        /// Return false for a drive, a network folder, or a folder that is part of Windows or contains it
        /// </summary>
        internal static bool isSafe(string path, out string reason) {
            reason = "";
            if (!Path.IsPathRooted(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) {
                reason = "it is not on a local drive";
                return false;
            }
            string normalized = normalize(path);
            // -- at least two levels, like d:\inetpub\site
            if (normalized.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length < 3) {
                reason = "it is too close to the root of the drive";
                return false;
            }
            foreach (Environment.SpecialFolder special in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }) {
                if (overlaps(path, Environment.GetFolderPath(special))) {
                    reason = "it is part of a Windows folder";
                    return false;
                }
            }
            return true;
        }
        //
        /// <summary>
        /// Return true if the folders are the same, or one is inside the other
        /// </summary>
        internal static bool overlaps(string pathA, string pathB) {
            if (string.IsNullOrEmpty(pathA) || string.IsNullOrEmpty(pathB)) { return false; }
            return contains(pathA, pathB) || contains(pathB, pathA);
        }
        //
        /// <summary>
        /// Return true if the folders are the same, or inner is inside outer
        /// </summary>
        internal static bool contains(string outer, string inner) {
            return normalize(inner).StartsWith(normalize(outer), StringComparison.OrdinalIgnoreCase);
        }
        //
        private static string normalize(string path) {
            return $"{Path.GetFullPath(path).TrimEnd('\\', '/')}\\";
        }
    }
}
