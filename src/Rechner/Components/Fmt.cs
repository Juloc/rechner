using Base.Ui;

namespace Rechner;

/// <summary>Numbers and sizes in the person's language: "9,1 GB", "3,4 GHz", "23 %", "41 Tg.". Used by the pages that write values of a machine.</summary>
public static class Fmt
{
    public static string Number(ref Html h, double value, int decimals)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Number(b, value, decimals, h.Texts.Format)]);
    }

    public static string Percent(ref Html h, double value) => Number(ref h, value, 0) + " %";

    /// <summary>A share with one decimal: "8,4 %" (a process's load is mostly small).</summary>
    public static string Percent1(ref Html h, double value) => Number(ref h, value, 1) + " %";

    /// <summary>Gigabytes with one decimal below ten, else whole.</summary>
    public static string Gb(ref Html h, double gb) => Number(ref h, gb, gb < 10 ? 1 : 0);

    public static string Mbs(ref Html h, double mbs) => Number(ref h, mbs, mbs < 10 ? 1 : 0) + " MB/s";

    /// <summary>The time a thing has run, in its largest unit ("41 Tg.", "2 Std.", "5 Min."), from minutes; the key of the unit is the page's text.</summary>
    public static void Uptime(ref Html h, int? minutes)
    {
        if (minutes is not { } m) { h.Text("–"); return; }
        if (m >= 1440) h.T("uptime.d", "n", Number(ref h, m / 1440, 0));
        else if (m >= 60) h.T("uptime.h", "n", Number(ref h, m / 60, 0));
        else h.T("uptime.m", "n", Number(ref h, m, 0));
    }

    /// <summary>A size of memory in megabytes: "612 MB", from one gigabyte "1,2 GB".</summary>
    public static string Mb(ref Html h, double mb) => mb >= 1000 ? Number(ref h, mb / 1000, 1) + " GB" : Number(ref h, mb, 0) + " MB";

    /// <summary>A package size in kilobytes: "310 kB", "2,1 MB".</summary>
    public static string Kb(ref Html h, double kb) => kb >= 1000 ? Number(ref h, kb / 1000, kb < 10000 ? 1 : 0) + " MB" : Number(ref h, kb, 0) + " kB";
}
