using System.IO;
using KK_CardManager.Core;

namespace KK_CardManager.Tests.TestUtil;

public static class TestLibrary
{
    /// <summary>儲存庫根目錄（有 KK_CardManager.slnx 的資料夾）。</summary>
    public static string RepoRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "KK_CardManager.slnx"))) return d.FullName;
            throw new DirectoryNotFoundException("找不到 KK_CardManager.slnx");
        }
    }

    /// <summary>女性角色區塊（作者、作品兩個類別，最愛資料夾是 作者\#Fevorite），UserData 在 <paramref name="tmp"/>\UserData。</summary>
    public static SectionConfig FemaleSection() => new Settings().Section("female");

    public static string UserData(TempDir tmp) => tmp["UserData"];

    public static Library Load(TempDir tmp, SectionConfig? section = null) =>
        Library.Load(section ?? FemaleSection(), UserData(tmp));

    /// <summary>從外部匯入一張角色卡，傳回載入好的區塊和那張卡。</summary>
    public static (Library Lib, Card Card) WithOneCard(TempDir tmp, string fileName = "KK_014000.png")
    {
        var lib = Load(tmp);
        var src = tmp.Write(Path.Combine("download", fileName), FakeCard.Chara("春野", "櫻"));
        var (card, _) = lib.Import(src);
        return (lib, card);
    }

    public static CategoryConfig Cat(this Library lib, string name) => lib.Categories.First(c => c.Name == name);
}
