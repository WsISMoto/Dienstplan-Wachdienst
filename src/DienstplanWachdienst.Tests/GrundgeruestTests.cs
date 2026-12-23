using System.Runtime.CompilerServices;
using DienstplanWachdienst.Common.Tests;
using DienstplanWachdienst.Core;

namespace DienstplanWachdienst.Tests;

public class GrundgeruestTests
{
    private static string Src([CallerFilePath] string datei = "") => Path.GetDirectoryName(Path.GetDirectoryName(datei))!;

    [Fact]
    public void Xaml_passt_zum_Design()
    {
        var fehler = XamlPruefung.Pruefen(Src());
        Assert.True(fehler.Count == 0, string.Join(Environment.NewLine, fehler));
    }

    [Fact]
    public void Versionstext()
    {
        Assert.Equal("2.0", Programm.VersionText(new Version(2, 0, 0, 0)));
        Assert.Equal("2.0.1", Programm.VersionText(new Version(2, 0, 1, 0)));
    }
}
