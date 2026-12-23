using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

#if DEBUG

[assembly: AssemblyConfiguration("Debug")]
[assembly: AssemblyDescription("Debug build, https://github.com/STranslate/STranslate")]
#else
[assembly: AssemblyConfiguration("Release")]
[assembly: AssemblyDescription("Release build, https://github.com/STranslate/STranslate")]
#endif

[assembly: AssemblyCompany("STranslate")]
[assembly: AssemblyProduct("STranslate")]
[assembly: AssemblyCopyright("The MIT License (MIT)")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: ComVisible(false)]
[assembly: AssemblyVersion("2.0.10.11")]
[assembly: AssemblyFileVersion("2.0.10.11")]
[assembly: AssemblyInformationalVersion("2.0.10-plus.11")]
[assembly: InternalsVisibleTo("STranslate.Tests")]
