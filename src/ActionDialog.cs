using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskDesk {
    public sealed class DialogEntry {
        public string Path { get; private set; }
        public string Value { get; private set; }
        public string Tone { get; private set; }
        public string Detail { get; private set; }

        internal DialogEntry(string path, string value = null, string tone = null, string detail = null) {
            Path = path;
            Value = value;
            Tone = tone;
            Detail = detail;
        }
    }

    internal static class ActionDialog {
        static T Get<T>(Window dialog, string name) where T : FrameworkElement {
            return (T)dialog.FindName(name);
        }

        static Window Create(string title, string description, string icon, string tone = null) {
            var dialog = UiTheme.ReadWindow("ActionDialog.xaml");
            UiTheme.WireChrome(dialog);
            dialog.Title = title;
            Get<TextBlock>(dialog, "DialogTitle").Text = title;
            var descriptionText = Get<TextBlock>(dialog, "Description");
            descriptionText.Text = description ?? "";
            if (string.IsNullOrEmpty(description)) descriptionText.Visibility = Visibility.Collapsed;
            var glyph = Get<System.Windows.Shapes.Path>(dialog, "HeaderGlyph");
            glyph.Data = (Geometry)dialog.FindResource(icon);
            if (tone != null) {
                glyph.Stroke = (Brush)dialog.FindResource(tone);
                Get<Border>(dialog, "HeaderTile").Background = (Brush)dialog.FindResource(tone + "Fill");
            }
            return dialog;
        }

        static void ShowEntries(Window dialog, IEnumerable<DialogEntry> entries, string heading, string left, string right) {
            Get<FrameworkElement>(dialog, "Details").Visibility = Visibility.Visible;
            Get<ListBox>(dialog, "Entries").ItemsSource = entries.ToArray();
            Get<TextBlock>(dialog, "LeftHeader").Text = left;
            Get<TextBlock>(dialog, "RightHeader").Text = right;
            Get<TextBlock>(dialog, "SectionTitle").Text = heading;
            Get<FrameworkElement>(dialog, "SectionHeading").Visibility = Visibility.Visible;
        }

        internal static Window CreateConfirmation(string title, string description, string warning, string action,
                IEnumerable<DialogEntry> entries, long count, string amount, bool irreversible) {
            var dialog = Create(title, description, "BinGlyph", irreversible ? "Danger" : "Info");
            var banner = Get<Border>(dialog, "Banner");
            banner.Visibility = Visibility.Visible;
            var bannerText = Get<TextBlock>(dialog, "BannerText");
            bannerText.Text = warning;
            if (!irreversible) {
                banner.Background = (Brush)dialog.FindResource("InfoFill");
                bannerText.Foreground = (Brush)dialog.FindResource("Info");
                Get<System.Windows.Shapes.Path>(dialog, "BannerGlyph").Stroke = bannerText.Foreground;
            }

            bool temporaryFiles = title == "确认清理临时文件";
            ShowEntries(dialog, entries, temporaryFiles ? "待清理文件" : "待处理项目",
                temporaryFiles ? "临时文件路径" : "文件或目录路径", "大小");
            Get<TextBlock>(dialog, "SectionCount").Text = "共 " + count + " 项";
            Get<Button>(dialog, "Back").Content = "取消";
            var confirm = Get<Button>(dialog, "Confirm");
            confirm.Visibility = Visibility.Visible;
            confirm.Content = action;
            if (!irreversible) confirm.Style = (Style)dialog.FindResource("PrimaryIconButton");
            confirm.Click += delegate { dialog.DialogResult = true; };
            if (amount != null) {
                Get<FrameworkElement>(dialog, "Total").Visibility = Visibility.Visible;
                Get<TextBlock>(dialog, "TotalValue").Text = amount;
                Get<TextBlock>(dialog, "TotalCount").Text = "共 " + count + " 项";
            }
            return dialog;
        }

        static DialogEntry OutcomeEntry(string text, string status, string tone) {
            string[] parts = text.Split(new[] { "   ·   " }, 2, StringSplitOptions.None);
            return new DialogEntry(parts[0], status, tone, parts.Length == 2 ? parts[1] : null);
        }

        internal static Window CreateResult(Outcome outcome, string verb, bool cache) {
            string description = cache ? "缓存清理已完成。" : "处理已结束。";
            if (cache) description += "已处理文件原占用 " + Format.Bytes(outcome.ProcessedAllocation) + "。";
            if (outcome.Skipped.Count > 0 || outcome.Failed.Count > 0) description += "可在明细查看未处理的项目和原因。";
            bool hasFailure = outcome.Failed.Count > 0;
            var dialog = Create("清理结果", description, hasFailure ? "InfoGlyph" : "CheckGlyph", hasFailure ? "Warn" : "Good");
            Get<FrameworkElement>(dialog, "ResultStats").Visibility = Visibility.Visible;
            Get<TextBlock>(dialog, "DoneLabel").Text = verb;
            Get<TextBlock>(dialog, "DoneValue").Text = outcome.Done.Count + " 项";
            Get<TextBlock>(dialog, "SkippedValue").Text = outcome.Skipped.Count + " 项";
            Get<TextBlock>(dialog, "FailedValue").Text = outcome.Failed.Count + " 项";
            if (outcome.Failed.Count > 0) {
                Get<Border>(dialog, "FailedCard").Background = (Brush)dialog.FindResource("DangerFill");
                Get<StackPanel>(dialog, "FailedText").SetValue(System.Windows.Documents.TextElement.ForegroundProperty,
                    dialog.FindResource("Danger"));
            }

            var rows = outcome.Failed.Select(text => OutcomeEntry(text, "失败", "Danger"))
                .Concat(outcome.Skipped.Select(text => OutcomeEntry(text, "已跳过", "Warn")))
                .Concat(outcome.Done.Select(path => new DialogEntry(path, verb, "Good")));
            ShowEntries(dialog, rows, "处理明细", "文件或目录路径", "处理状态");
            var close = Get<Button>(dialog, "Back");
            close.Style = (Style)dialog.FindResource("PrimaryButton");
            close.IsDefault = true;
            return dialog;
        }

        internal static void ShowNotes(Window owner, string title, string description, IEnumerable<string> notes) {
            var dialog = Create(title, description, "InfoGlyph");
            dialog.Height = 455;
            ShowEntries(dialog, notes.Select(note => new DialogEntry(note)), "明细", "项目", "");
            Get<Button>(dialog, "Back").IsDefault = true;
            UiTheme.ShowModal(owner, dialog);
        }

        internal static void ShowMessage(Window owner, string text) {
            var dialog = Create("磁盘管理器", text, "InfoGlyph", "Info");
            dialog.Width = 520;
            dialog.Height = 250;
            dialog.MinHeight = 210;
            Get<Button>(dialog, "Back").IsDefault = true;
            UiTheme.ShowModal(owner, dialog);
        }

        internal static void ShowText(Window owner, string title, string text, double height, bool selectAll = false) {
            var dialog = Create(title, null, "InfoGlyph");
            dialog.Height = height;
            dialog.MinHeight = 240;
            dialog.Width = 620;
            var box = Get<TextBox>(dialog, "CopyableText");
            box.Visibility = Visibility.Visible;
            box.Margin = new Thickness(22, 12, 22, 15);
            box.Text = text;
            if (selectAll) dialog.Loaded += delegate { box.Focus(); box.SelectAll(); };
            Get<Button>(dialog, "Back").IsDefault = true;
            UiTheme.ShowModal(owner, dialog);
        }
    }
}
