namespace AdbLogCat.Core.Model;

/// <summary>设备上的一个进程。</summary>
public readonly record struct ProcessInfo(int Pid, string Name)
{
    /// <summary>去掉 <c>:remote</c> 之后的宿主包名。</summary>
    public string BasePackage => Name.Split(':', 2)[0];

    public override string ToString() => $"{Name} ({Pid})";
}
