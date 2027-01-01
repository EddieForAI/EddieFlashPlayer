// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Reflection;

namespace MpvNet;

public static class AppInfo
{
    public static string Product => GetAssemblyAttribute<AssemblyProductAttribute>().Product;
    public static Version Version => Assembly.GetEntryAssembly()!.GetName().Version!;

    /// <summary>信息版本（含 -R1 等后缀；与发布包文件名版本一致，
    /// V0.5.2-R1 要求程序内部版本与发布文件名一致）。</summary>
    public static string Informational =>
        Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? Version.ToString();
    static T GetAssemblyAttribute<T>() => (T)(object)Assembly.GetEntryAssembly()!.GetCustomAttributes(typeof(T)).First();
}
