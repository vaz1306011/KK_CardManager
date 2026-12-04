using System.Windows;
using System.Windows.Media.Imaging;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>一件衣服的顯示資料。</summary>
public sealed record OutfitPartView(string SlotName, string Name, BitmapSource? Image, string? Placeholder, bool IsMissing, string ToolTip);

/// <summary>一套服裝的顯示資料。</summary>
public sealed record OutfitView(string Title, IReadOnlyList<OutfitPartView> Parts);

/// <summary>列出角色卡每套服裝用到的衣服，附上遊戲選單裡的縮圖，方便認出哪套是哪種服裝。</summary>
public partial class OutfitWindow : Window
{
    public OutfitWindow(string cardName, IReadOnlyList<OutfitView> outfits)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        Title = $"檢視服裝 - {cardName}";
        int missing = outfits.Sum(o => o.Parts.Count(p => p.IsMissing));
        SummaryText.Text = $"共 {outfits.Count} 套服裝" + (missing > 0 ? $"，有 {missing} 件衣服找不到（缺少模組或是這個遊戲沒有的衣服）。" : "。") +
                           "縮圖是遊戲選單裡的圖示，顏色和花紋是衣服原本的樣子，不是卡片改過的顏色。";
        OutfitList.ItemsSource = outfits;
    }

    /// <summary>讀卡片的服裝並找出每件衣服的名稱和縮圖（在背景執行緒呼叫）。</summary>
    public static List<OutfitView> Load(string cardPath, string gameRoot)
    {
        var outfits = CardOutfits.Read(cardPath);
        using var catalog = new ClothesCatalog(gameRoot);
        return outfits.Select(o => new OutfitView($"{o.Index + 1}. {o.Name}", PartViews(o, catalog))).ToList();
    }

    private static List<OutfitPartView> PartViews(Outfit outfit, ClothesCatalog catalog)
    {
        var result = new List<OutfitPartView>();
        foreach (var part in outfit.Parts)
        {
            var item = catalog.Find(part);
            if (part is { Id: 0, ModGuid: null } || IsNone(item)) continue; // 沒穿
            result.Add(PartView(part, item, catalog));

            // 上衣是水手服或制服外套時，接著列出三個零件
            if (part.Category == 105 && item?.Kind is 1 or 2)
            {
                foreach (var sub in item.Kind == 1 ? outfit.SailorParts : outfit.JacketParts)
                {
                    var subItem = catalog.Find(sub);
                    if (!IsNone(subItem)) result.Add(PartView(sub, subItem, catalog));
                }
            }
        }
        return result;
    }

    /// <summary>遊戲清單裡代表「沒有」的項目（名稱是「なし」，有些模組也用這個名稱）。</summary>
    private static bool IsNone(ClothesItem? item) => item is { Name: "なし" };

    private static OutfitPartView PartView(OutfitPart part, ClothesItem? item, ClothesCatalog catalog)
    {
        var source = part.ModGuid != null ? $"模組：{part.ModGuid}" : "遊戲原本的衣服";
        if (item == null)
        {
            var reason = part.ModGuid != null && !catalog.IsInstalled(part.ModGuid) ? "缺少模組" : "找不到";
            return new OutfitPartView(part.SlotName, reason, null, reason, true,
                $"{part.SlotName}：{reason}\n{source}\n編號：{part.Id}");
        }
        var image = catalog.Thumbnail(item);
        var name = string.IsNullOrWhiteSpace(item.Name) ? $"（編號 {part.Id}）" : item.Name;
        return new OutfitPartView(part.SlotName, name, image, image == null ? "沒有縮圖" : null, false,
            $"{part.SlotName}：{name}\n{source}\n編號：{part.Id}");
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
