namespace Rechner.Hosts;

/// <summary>What a mount is for a person: it says what happens when it is full.</summary>
public enum DiskPlace { System, Boot, Other }

/// <summary>A disk in plain words. Pure.</summary>
public static class DiskRules
{
    public static DiskPlace Place(string mount) =>
        mount == "/" ? DiskPlace.System : mount == "/boot" || mount.StartsWith("/boot/", StringComparison.Ordinal) ? DiskPlace.Boot : DiskPlace.Other;

    /// <summary>The last part of the mount ("/mnt/data" is "data").</summary>
    public static string Name(string mount) => mount.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : mount;

    /// <summary>The ending of the text keys that differ by place.</summary>
    public static string Word(string mount) => Place(mount).ToString().ToLowerInvariant();
}
