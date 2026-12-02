////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      version_utils.cs
//
//  Abstract:
//      Version utilities for Compose.
//

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing version operations for Compose.
    /// </summary>
    internal static class VersionUtils
    {
        /// <summary>
        /// Returns the version information for the application.
        /// </summary>
        internal static string GetComposeVersion()
        {
            var sb = new StringBuilder();
            Assembly current = Assembly.GetExecutingAssembly();
            AppendAssemblyVersionInfo(current, sb);
            var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
            sb.AppendFormat("{0,-22}: {1}\n", "Framework/RuntimeId",
                RuntimeInformation.FrameworkDescription + "/" + RuntimeInformation.RuntimeIdentifier);
            sb.AppendFormat("{0,-22}: {1}\n", "Runtime Version", Environment.Version);
            sb.AppendFormat("{0,-22}: {1}\n", "RuntimeDirectory", runtimeDirectory);
            var dotnetName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            var dotnetPath = Path.GetFullPath(Path.Combine(
                runtimeDirectory,
                "..",
                "..",
                "..",
                dotnetName));
            sb.AppendFormat("{0,-22}: {1}\n", "dotnet",
                File.Exists(dotnetPath) ? dotnetPath : "not found");
            return sb.ToString();
        }

        /// <summary>
        /// Gets the simple version information for the application.
        /// </summary>
        internal static string GetSimpleComposeVersion()
        {
            Assembly current = Assembly.GetExecutingAssembly();
            var version = current.GetName().Version;
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }

        /// <summary>
        /// Gets the GitHub Copilot SDK version loaded by Compose.
        /// </summary>
        internal static string GetCopilotSdkVersion()
        {
            var assembly = typeof(GitHub.Copilot.CopilotClient).Assembly;
            var information = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(information)) return information.Split('+')[0];
            var version = assembly.GetName().Version;
            return version is null ? "-" : $"{version.Major}.{version.Minor}.{version.Build}";
        }

        /// <summary>
        /// Gets the Compose CLI executable path for the current process.
        /// </summary>
        internal static string GetComposeCliPath() =>
            Environment.ProcessPath
            ?? Assembly.GetEntryAssembly()?.Location
            ?? Assembly.GetExecutingAssembly().Location;

        /// <summary>
        /// Appends version information for the specified assembly to the provided <see cref="StringBuilder"/>.
        /// </summary>
        private static void AppendAssemblyVersionInfo(Assembly assembly, StringBuilder sb)
        {
            if (assembly is not null) {
                var location = assembly.Location;
                var version = assembly.GetName().Version;
                var information = ((AssemblyInformationalVersionAttribute)
                Attribute.GetCustomAttribute(assembly,
                    typeof(AssemblyInformationalVersionAttribute))).InformationalVersion;
                sb.AppendFormat("{0,-22}: {1}\n", Path.GetFileName(location), information);
            }
        }
    }
}