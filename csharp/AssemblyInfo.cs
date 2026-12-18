using System.Reflection;

// Without these attributes Windows shows a fallback string (looked like random
// letters/numbers) in Task Manager, the file properties sheet and the tray.
// AssemblyTitle doubles as the FileDescription Task Manager displays.
[assembly: AssemblyTitle("RustPixel")]
[assembly: AssemblyDescription("RustPixel - Dynamic Island for Windows 10 and 11")]
[assembly: AssemblyProduct("RustPixel")]
[assembly: AssemblyCompany("RustPixel")]
[assembly: AssemblyCopyright("Copyright (c) 2026 RustPixel")]
[assembly: AssemblyTrademark("RustPixel")]
// The number comes from version.txt at build time (RustPixel.Core.AppVersion).
[assembly: AssemblyVersion(RustPixel.Core.AppVersion.Value)]
[assembly: AssemblyFileVersion(RustPixel.Core.AppVersion.Value)]
[assembly: AssemblyInformationalVersion(RustPixel.Core.AppVersion.Value)]
