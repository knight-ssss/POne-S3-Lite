using System.Reflection;

[assembly: AssemblyVersion(POneVersion.Number)]
[assembly: AssemblyFileVersion(POneVersion.Number)]
[assembly: AssemblyInformationalVersion(POneVersion.Number)]

internal static class POneVersion
{
#if PONE_TEST
    public const string Number = "1.0.59.11";
#else
    public const string Number = "1.0.0";
#endif
    public const string DisplayName = "简化版 " + Number;
}
