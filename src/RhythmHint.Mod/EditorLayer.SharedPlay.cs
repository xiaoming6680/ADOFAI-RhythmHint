using System;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private string? _browseForPlay;

    // 导入不改变玩家的手序选择。先找同曲候选，载入后再用实际砖块校验。
    private void OfferImported(FingeringShare.Installed result, CustomFingering hand)
    {
        var here = CurrentLevelEntry();
        var key = CustomFingering.SongKey(hand.Song, hand.Artist);
        var title = CustomFingering.PlainText(hand.Song);
        var entry = result.LevelPath != null
            ? new LibEntry(result.LevelPath, hand.Song, hand.Artist, _library.Find(result.LevelPath),
                here != null && SamePath(here.Path, result.LevelPath))
            : here != null && hand.Charts.Contains(_currentChart) ? here : null;
        var several = false;
        if (entry == null && key != "|")
        {
            var matches = _library.Levels.Where(l => l.SongKey == key).Take(2).ToList();
            several = matches.Count > 1;
            if (matches.Count == 1)
            {
                var level = matches[0];
                entry = new LibEntry(level.Path, level.Header.Song, level.Header.Artist, level,
                    here != null && SamePath(here.Path, level.Path));
            }
        }

        var heading = Lang.T("手序已导入");
        var summary = result.Name + " · " + hand.Keys + "K";
        if (ADOBase.isLevelEditor || ReplayPlayer.Active)
        {
            _modal = new Modal(heading, Lang.T("手序已导入。进入对应关卡即可使用。"),
                (Lang.T("返回曲库"), ButtonKind.Normal, () => _modal = null))
            { Subject = summary };
            return;
        }

        if (entry == null)
        {
            var tip = several ? Lang.T("找到多个同名关卡。请选择对应版本，再点手序卡片游玩。")
                : Lang.T("这份手序不含关卡。请打开对应的 .adofai 文件，或先订阅关卡，再从曲库选择手序。");
            _modal = new Modal(heading, tip,
                (Lang.T("返回曲库"), ButtonKind.Ghost, () => _modal = null),
                (Lang.T("选择关卡"), ButtonKind.Normal, () =>
                {
                    _modal = null;
                    SwitchTab(1);
                    _libQuery = title;
                    _libCard = null;
                    _entriesKey.Tab = -1;
                }
            ),
                (Lang.T("打开关卡文件"), ButtonKind.Primary, () =>
                {
                    _modal = null;
                    OpenBrowser();
                    _browseForPlay = result.Name;
                }
            ))
            { Subject = summary };
            return;
        }

        void Start(bool play)
        {
            _modal = null;
            StartLevel(entry, result.Name, play);
        }

        _modal = new Modal(heading, Lang.T("游玩会记住本关的手序选择，可在「专属手序」中更改。"),
            (Lang.T("返回曲库"), ButtonKind.Ghost, () => _modal = null),
            (Lang.T("开始编辑"), ButtonKind.Normal, () => Start(false)),
            (Lang.T("直接游玩"), ButtonKind.Primary, () => Start(true)))
        { Subject = summary };
    }

    private void UseForPlay(string path, string name, LevelSnapshot snapshot)
    {
        var overlay = Main.Overlay!;
        var hand = overlay.Fingerings.Get(name);
        var chart = CustomFingering.ChartPrint(snapshot.Hits);
        if (hand == null || !KeyLayout.IsMode(hand.Keys) || snapshot.Hits.Count == 0 || !SamePath(path, LevelPathNow()))
        {
            Toast(Lang.T("无法使用这份手序，请检查文件和关卡。"), false);
            return;
        }

        if (!GameReader.TryGetLevel(out var level, out _)) return;
        var settings = Main.Settings;
        var plans = new LevelPlans(snapshot.Hits, settings.ToFingering(levelBeat: snapshot.LevelBeat), GameReader.ReadPath(level, snapshot.Hits), GameReader.ReadTempo(level));
        var match = FingeringMatcher.ApplySelected(hand, snapshot.Hits, plans.Automatic(hand.Keys), settings.LeftHanded, hand.Keys);
        var preview = new MatchPreview(match.MatchedHits, match.TotalHits);
        var subject = hand.Keys + "K    ·    " + name;
        if (match.Ratio < FingeringMatcher.MinRatio)
        {
            if (match.MatchedHits > 0)
            {
                _modal = new Modal(Lang.T("手序与关卡不匹配"),
                    Lang.T("差异较大，无法直接游玩。可以打开编辑器检查自动补齐的部分。本关原有的手序选择已保留。"),
                    (Lang.T("返回曲库"), ButtonKind.Normal, () => _modal = null),
                    (Lang.T("打开修复"), ButtonKind.Primary, () =>
                    {
                        _modal = null;
                        if (CurrentLevelEntry() is { } here && SamePath(path, here.Path) && ReferenceEquals(overlay.Fingerings.Get(name), hand))
                            StartLevel(here, name, false);
                        else
                            Toast(Lang.T("无法使用这份手序，请检查文件和关卡。"), false);
                    }
                ))
                { Kind = PromptKind.Warning, Subject = subject, Match = preview };
                return;
            }

            _modal = new Modal(Lang.T("手序与关卡不匹配"),
                Lang.T("请在曲库选择其他版本。本关原有的手序选择已保留。"),
                (Lang.T("返回曲库"), ButtonKind.Normal, () => _modal = null))
            { Kind = PromptKind.Warning, Subject = subject, Match = preview };
            return;
        }

        var auto = !settings.AutoKeyCount && settings.KeyCount != hand.Keys;
        void Apply()
        {
            _modal = null;
            if (!SamePath(path, LevelPathNow()) || !ReferenceEquals(overlay.Fingerings.Get(name), hand) ||
                overlay.Current.Snapshot is not { } current || CustomFingering.ChartPrint(current.Hits) != chart)
            {
                Toast(Lang.T("无法使用这份手序，请检查文件和关卡。"), false);
                return;
            }

            settings.UseCustomFingering = true;
            if (auto) settings.AutoKeyCount = true;
            settings.ShowLanes = true;
            FingeringSource.Remember(settings, chart, name);
            settings.Save(Main.Mod);
            overlay.RequestRebuild();
            Close();
            _canResume = false;
        }

        var note = Lang.T("游玩会记住本关的手序选择，可在「专属手序」中更改。");
        if (auto) note += "\n" + Lang.T("将切换为自动键数，其他关卡也会使用自动键数。");
        if (!settings.UseCustomFingering) note += "\n" + Lang.T("将开启使用专属手序。");
        if (!settings.ShowLanes) note += "\n" + Lang.T("将开启下落提示。");
        if (!hand.Charts.Contains(chart) || match.MatchedHits != match.TotalHits)
            note += "\n" + Lang.T("谱面版本可能不同，未对上的部分将自动排键。");
        _modal = new Modal(Lang.T("使用这份手序游玩？"), note,
            (Lang.T("取消"), ButtonKind.Normal, () => _modal = null),
            (Lang.T("直接游玩"), ButtonKind.Primary, Apply))
        { Kind = PromptKind.Play, Subject = subject, Match = preview };
    }
}
