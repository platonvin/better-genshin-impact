using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoSkip.Assets;
using BetterGenshinImpact.GameTask.AutoSkip.Audio;
using BetterGenshinImpact.GameTask.AutoSkip.Model;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Linq;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.SkillCd;
using BetterGenshinImpact.Service.I18n;
using Microsoft.Extensions.Logging;
using Wpf.Ui;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class TriggerSettingsPageViewModel : ViewModel
{
    // 下拉选项通过 I18nService 翻译显示，存档仍以中文原文为准（见 SelectedClickChatOption 映射）。
    // NOTE: dropdown items are translated for display; canonical stored values stay zh-Hans.
    [ObservableProperty] private string[] _clickChatOptionNames = [I18nService.Instance.Translate("优先选择第一个选项"), I18nService.Instance.Translate("随机选择选项"), I18nService.Instance.Translate("优先选择最后一个选项"), I18nService.Instance.Translate("不选择选项")];

    [ObservableProperty] private string[] _selectChatOptionTypeNames = [SelectChatOptionTypes.UseMouse, SelectChatOptionTypes.UseInteractionKey];

    [ObservableProperty] private string[] _pickOcrEngineNames = [PickOcrEngineEnum.Paddle.ToString(), PickOcrEngineEnum.Yap.ToString()];

    [ObservableProperty] private bool _isBlacklistAutoPickMode;

    [ObservableProperty] private bool _isWhitelistAutoPickMode;

    [ObservableProperty] private List<string> _pickButtonNames;

    [ObservableProperty] private Dictionary<string, string> _pictureInPictureSourceTypeDict =
        new()
        {
            { nameof(PictureSourceType.CaptureLoop), I18nService.Instance.Translate("60帧模式") },
            { nameof(PictureSourceType.TriggerDispatcher), I18nService.Instance.Translate("截图器供图") }
        };

    /// <summary>
    /// 对话选项的中文标准值（存档与逻辑判断以此为准，英文仅用于显示）。
    /// Canonical zh-Hans values for ClickChatOption; config/logic always compare against these.
    /// </summary>
    private static readonly string[] ClickChatOptionCanonicalNames = ["优先选择第一个选项", "随机选择选项", "优先选择最后一个选项", "不选择选项"];

    /// <summary>
    /// 下拉框显示值与中文标准值互转（语言切换后需重启生效）。
    /// Maps between translated display strings and canonical zh-Hans stored values.
    /// </summary>
    public string SelectedClickChatOption
    {
        get => ToDisplayClickChatOption(Config.AutoSkipConfig.ClickChatOption);
        set
        {
            Config.AutoSkipConfig.ClickChatOption = ToCanonicalClickChatOption(value);
            OnPropertyChanged();
        }
    }

    private static string ToDisplayClickChatOption(string? canonical)
    {
        if (string.IsNullOrEmpty(canonical))
        {
            return I18nService.Instance.Translate(ClickChatOptionCanonicalNames[0]);
        }

        // 已是标准中文值则按当前语言翻译；英文旧存档也做兼容
        var canonicalMatch = ClickChatOptionCanonicalNames.FirstOrDefault(c => c == canonical);
        if (canonicalMatch != null)
        {
            return I18nService.Instance.Translate(canonicalMatch);
        }

        var enMatch = ClickChatOptionEnglishNames.Value.FirstOrDefault(e => e == canonical);
        if (enMatch != null)
        {
            var idx = Array.IndexOf(ClickChatOptionEnglishNames.Value, enMatch);
            return I18nService.Instance.Translate(ClickChatOptionCanonicalNames[idx]);
        }

        return canonical;
    }

    private static readonly Lazy<string[]> ClickChatOptionEnglishNames = new(() => ["Prioritize the first option", "Randomize option selection", "Prioritize the last option", "Don't select any option"]);

    private static string ToCanonicalClickChatOption(string? display)
    {
        if (string.IsNullOrEmpty(display))
        {
            return ClickChatOptionCanonicalNames[0];
        }

        for (var i = 0; i < ClickChatOptionCanonicalNames.Length; i++)
        {
            var canonical = ClickChatOptionCanonicalNames[i];
            if (display == canonical || display == I18nService.Instance.Translate(canonical) || display == ClickChatOptionEnglishNames.Value[i])
            {
                return canonical;
            }
        }

        return display;
    }

    public AllConfig Config { get; set; }

    public DialogueOptionVoiceDiagnosticState VoiceDiagnosticState { get; }

    private readonly INavigationService _navigationService;

    [ObservableProperty] private List<string> _hangoutCharacters;

    [ObservableProperty] private List<string> _hangoutEndings = [];

    [ObservableProperty] private string? _hangoutCharacter;

    /// <summary>自动配音卡片的模型：开关、运行状态与设置入口。</summary>
    public QuestVoiceCardViewModel QuestVoice { get; }

    public TriggerSettingsPageViewModel(
        IConfigService configService,
        INavigationService navigationService,
        DialogueOptionVoiceDiagnosticState voiceDiagnosticState,
        QuestVoiceCardViewModel questVoice)
    {
        Config = configService.Get();
        QuestVoice = questVoice;
        VoiceDiagnosticState = voiceDiagnosticState;
        _navigationService = navigationService;
        _hangoutCharacters = HangoutConfig.Instance.HangoutCharacters;
        _hangoutCharacter = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        UpdateHangoutEndings();
        UpdateAutoPickModeVisibility();

        _pickButtonNames = new List<string> { "F", "E", "G" };
        if (!string.IsNullOrEmpty(Config.AutoPickConfig.PickKey)
            && Config.AutoPickConfig.PickKey.Length == 1
            && char.IsUpper(Config.AutoPickConfig.PickKey[0])
            && !_pickButtonNames.Contains(Config.AutoPickConfig.PickKey))
        {
            _pickButtonNames.Add(Config.AutoPickConfig.PickKey);
        }
    }

    partial void OnHangoutCharacterChanged(string? value)
    {
        Config.AutoSkipConfig.AutoHangoutCharacterChoose = value ?? string.Empty;
        UpdateHangoutEndings();
    }

    private void UpdateHangoutEndings()
    {
        var character = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        HangoutEndings = !string.IsNullOrEmpty(character)
                         && HangoutConfig.Instance.HangoutEndings.TryGetValue(character, out var endings)
            ? endings
            : [];

        if (!HangoutEndings.Contains(Config.AutoSkipConfig.AutoHangoutEndChoose))
        {
            Config.AutoSkipConfig.AutoHangoutEndChoose = HangoutEndings.Count > 0 ? HangoutEndings[0] : string.Empty;
        }
    }

    [RelayCommand]
    private void OnOpenBlacklistModeConfig()
    {
        var window = new AutoPickBlacklistConfigWindow(Config.AutoPickConfig)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OnOpenWhitelistModeConfig()
    {
        var window = new AutoPickWhitelistConfigWindow(Config.AutoPickConfig)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OnAutoPickModeChanged(AutoPickMode mode)
    {
        // 拾取模式是名单缓存键的一部分，自动拾取下一次拾取时按新模式重读名单
        Config.AutoPickConfig.Mode = mode;
        UpdateAutoPickModeVisibility();
    }

    private void UpdateAutoPickModeVisibility()
    {
        IsBlacklistAutoPickMode = Config.AutoPickConfig.Mode == AutoPickMode.Blacklist;
        IsWhitelistAutoPickMode = Config.AutoPickConfig.Mode == AutoPickMode.Whitelist;
    }

    // [RelayCommand]
    // private void OnOpenReExploreCharacterBox(object sender)
    // {
    //     var str = PromptDialog.Prompt("请使用派遣界面展示的角色名，英文逗号分割，从左往右优先级依次降低。\n示例：菲谢尔,班尼特,夜兰,申鹤,久岐忍",
    //         "派遣角色优先级配置", Config.AutoSkipConfig.AutoReExploreCharacter);
    //     Config.AutoSkipConfig.AutoReExploreCharacter = str.Replace("，", ",").Replace(" ", "");
    // }

    [RelayCommand]
    private void OnRemoveSkillCdRule(SkillCdRule rule)
    {
        if (TemporarySkillCdCollection != null && rule != null)
        {
            TemporarySkillCdCollection.Remove(rule);
        }
    }

    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<SkillCdRule> _temporarySkillCdCollection;

    [RelayCommand]
    private void OnEditSkillCdConfig()
    {
        var configList = Config.SkillCdConfig.CustomCdList;
        
        var window = new SkillCdConfigWindow(configList)
        {
            Owner = Application.Current.MainWindow
        };
        
        window.Closed += (s, e) => 
        {
            // 技能 CD 每次都实时读取 CustomCdList，不需要刷新触发器
            Config.SkillCdConfig.CustomCdList = window.GetValidRules();
        };

        window.ShowDialog();
    }

    [RelayCommand]
    private void ToggleVoiceDiagnosticRecording()
    {
        VoiceDiagnosticState.ToggleRecording();
    }

    [RelayCommand]
    public void OnGoToHotKeyPage()
    {
        _navigationService.Navigate(typeof(HotKeyPage));
    }
}
