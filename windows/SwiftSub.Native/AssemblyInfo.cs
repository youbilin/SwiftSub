using System.Runtime.InteropServices;

// R-08: Prevent CWD/PATH DLL hijacking while resolving swiftsub_ffi.dll next to the assembly/app
// and OS/VCRuntime dependencies strictly from Windows SafeDirectories.
[assembly: DefaultDllImportSearchPaths(
    DllImportSearchPath.AssemblyDirectory
    | DllImportSearchPath.ApplicationDirectory
    | DllImportSearchPath.SafeDirectories)]
