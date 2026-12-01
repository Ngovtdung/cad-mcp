// Chạy tests\HistoryTests.cs trên .NET 8 / .NET 10 (HistNet.csproj). Helper Check/Eq/Junction/Wipe/PWipe/PFile như tests\AttachTests.cs. Mã thoát = số lỗi
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

static partial class AttachTests
{
    static int n, fail;
    static void Check(string label, bool ok, string detail)
    {
        n++;
        if (!ok) { fail++; Console.WriteLine("FAIL " + label + (detail != null ? "\n  " + detail : "")); }
    }
    static void Eq(string label, object got, object want) { Check(label, Equals(got, want), "got:  " + got + "\n  want: " + want); }
    static void Junction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", "/d /c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
    }
    static void Wipe(string dir, params string[] links)
    {
        foreach (string l in links) { try { Directory.Delete(Path.Combine(dir, l), false); } catch (Exception) { } }
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }
    static void PWipe(string d, params string[] links) { Wipe(d, links); }
    static void PFile(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, "x"); }

    [STAThread]
    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("runtime: " + Environment.Version);
        HistoryTests();
        Console.WriteLine((n - fail) + "/" + n + " PASS");
        return fail;
    }
}
