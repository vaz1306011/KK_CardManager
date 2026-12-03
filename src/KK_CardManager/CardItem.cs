using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using KK_CardManager.Core;

namespace KK_CardManager;

public sealed class CardItem(string path) : INotifyPropertyChanged
{
    public string SourcePath { get; } = path;
    public string FileName { get; } = Path.GetFileName(path);

    private BitmapImage? _thumbnail;
    public BitmapImage? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

    private CardInfo _info = new(CardType.Unknown, null);
    public CardInfo Info
    {
        get => _info;
        set { Set(ref _info, value); OnPropertyChanged(nameof(Description)); }
    }

    public string Description => Info.Type switch
    {
        CardType.Chara => Info.Name is { } n ? $"角色卡：{n}" : "角色卡",
        CardType.Coordinate => "服裝卡",
        CardType.Scene => "場景卡",
        _ => "無法辨識的卡片",
    };

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _done;
    public bool Done { get => _done; set => Set(ref _done, value); }

    public async Task LoadAsync()
    {
        var (info, thumb) = await Task.Run(() =>
        {
            var i = CardReader.Read(SourcePath);
            BitmapImage? t = null;
            try
            {
                t = new BitmapImage();
                t.BeginInit();
                t.CacheOption = BitmapCacheOption.OnLoad; // 讀完就放開檔案，之後才能刪除原檔
                t.DecodePixelWidth = 120;
                t.UriSource = new Uri(SourcePath);
                t.EndInit();
                t.Freeze();
            }
            catch (Exception)
            {
                t = null;
            }
            return (i, t);
        });
        Info = info;
        Thumbnail = thumb;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }
}
