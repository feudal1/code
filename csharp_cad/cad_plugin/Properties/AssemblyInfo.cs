using System.Reflection;

[assembly: AssemblyTitle("cad_plugin")]
[assembly: AssemblyProduct("cad_plugin")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyConfiguration("")]
#if DEBUG
// Debug 热重载：每次编译不同 Revision，避免 AppDomain 按 identity 复用时命中旧 cad_plugin.dll
[assembly: AssemblyVersion("1.0.0.*")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
#endif
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]
