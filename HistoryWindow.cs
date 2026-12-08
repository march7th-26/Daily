using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace DailyTodo
{
    public class HistoryWindow : ThemedWindow
    {
        readonly TodoStore store;
        readonly JournalStore journal;
        readonly Action changed;
        internal readonly StackPanel Records = new StackPanel();
        readonly TextBlock count = new TextBlock { Foreground = Color("#67756C"), Margin = new Thickness(0, 4, 0, 12) };
        readonly StackPanel filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        string filter = "全部";

        public HistoryWindow(Window owner, TodoStore store, Action changed, JournalStore journal = null) : base(owner, "历史记录", 510, 580)
        {
            this.store = store; this.changed = changed; this.journal = journal;
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Body.RowDefinitions.Add(new RowDefinition());
            Body.Children.Add(count);
            Grid.SetRow(filters, 1);
            Body.Children.Add(filters);
            foreach (string name in new[] { "全部", "待办", "日志" })
            {
                var button = Button(name, "筛选" + name);
                button.Margin = new Thickness(0, 0, 8, 0);
                button.Tag = name;
                button.Click += delegate(object sender, RoutedEventArgs e) { filter = (string)((Button)sender).Tag; Render(); };
                filters.Children.Add(button);
            }
            var scroll = new ScrollViewer { Content = Records, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroll, 2); Body.Children.Add(scroll);
            Render();
        }

        internal static string TimeLabel(DateTime? time) { return time.HasValue ? time.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "未记录"; }

        internal void Render()
        {
            Records.Children.Clear();
            foreach (Button button in filters.Children)
                button.Background = Color((string)button.Tag == filter ? "#E0EBE2" : "#EBF0E7");
            var tasks = filter == "日志" ? new List<TodoItem>() : store.Data.Items.Where(t => t.Archived).ToList();
            var entries = filter == "待办" || journal == null ? new List<JournalEntry>() : journal.Data.Entries.ToList();
            var records = new List<object>();
            records.AddRange(tasks);
            records.AddRange(entries);
            records.Sort(delegate(object a, object b) { return RecordDate(b).CompareTo(RecordDate(a)); });
            count.Text = "共 " + records.Count + " 项 · 仅保存在本机";
            if (records.Count == 0)
            {
                Records.Children.Add(new TextBlock
                {
                    Text = filter == "日志" ? "还没有日志记录\n速记归档后会保留在这里。" : "还没有归档记录\n归档后的待办会保留在这里。",
                    TextAlignment = TextAlignment.Center, Margin = new Thickness(12, 70, 12, 12),
                    Foreground = Color("#67756C"), LineHeight = 26
                });
                return;
            }
            foreach (object record in records)
            {
                var task = record as TodoItem;
                if (task != null) Records.Children.Add(TaskCard(task));
                else Records.Children.Add(JournalCard((JournalEntry)record));
            }
        }

        static DateTime RecordDate(object record)
        {
            var task = record as TodoItem;
            if (task != null) return task.ArchivedAt ?? DateTime.MinValue;
            return ((JournalEntry)record).CreatedAt;
        }

        Border TaskCard(TodoItem item)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
            content.Children.Add(new TextBlock { Text = "创建  " + TimeLabel(item.CreatedAt) + "\n完成  " + (item.Done ? TimeLabel(item.CompletedAt) : "未完成") + "\n归档  " + TimeLabel(item.ArchivedAt),
                Foreground = Color("#67756C"), LineHeight = 22 });
            if (item.Subtasks.Count > 0)
            {
                var children = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var child in item.Subtasks)
                    children.Children.Add(new TextBlock { Text = (child.Done ? "✓ " : "○ ") + child.Text, TextWrapping = TextWrapping.Wrap,
                        Foreground = Color("#67756C"), FontSize = 12, LineHeight = 20 });
                content.Children.Add(children);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var restore = Button("恢复到待办", "恢复：" + item.Text);
            restore.Click += delegate { store.Restore(item.Id); changed(); Render(); };
            var delete = Button("删除", "删除历史记录：" + item.Text); delete.Margin = new Thickness(8, 0, 0, 0); delete.Foreground = Color("#93665E");
            delete.Click += delegate {
                if (DailyDialog.Confirm(this, "删除记录", "删除后无法从历史记录恢复这条待办。", "删除", "保留")) { store.Delete(item.Id); changed(); Render(); }
            };
            actions.Children.Add(restore); actions.Children.Add(delete); content.Children.Add(actions);
            return new Border { CornerRadius = new CornerRadius(12), Background = Color("#F0F2EC"), BorderBrush = Color("#E2E6DD"), BorderThickness = new Thickness(1), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = content };
        }

        Border JournalCard(JournalEntry entry)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 22, Margin = new Thickness(0, 0, 0, 10) });
            content.Children.Add(new TextBlock { Text = "日志  " + TimeLabel(entry.CreatedAt), Foreground = Color("#67756C") });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var edit = Button("编辑", "编辑日志：" + entry.Text);
            edit.Click += delegate {
                var editor = new JournalEditorWindow(this, journal, entry);
                if (editor.ShowDialog() == true) Render();
            };
            var delete = Button("删除", "删除日志：" + entry.Text); delete.Margin = new Thickness(8, 0, 0, 0); delete.Foreground = Color("#93665E");
            delete.Click += delegate {
                if (journal.Delete(entry.Id)) Render();
                else DailyDialog.Info(this, "删除失败", journal.Error ?? "无法删除这条日志。");
            };
            actions.Children.Add(edit); actions.Children.Add(delete); content.Children.Add(actions);
            return new Border { CornerRadius = new CornerRadius(12), Background = Color("#F0F2EC"), BorderBrush = Color("#E2E6DD"), BorderThickness = new Thickness(1), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = content };
        }
    }

    public class JournalEditorWindow : ThemedWindow
    {
        public JournalEditorWindow(Window owner, JournalStore journal, JournalEntry entry)
            : base(owner, "编辑日志", 440, 360)
        {
            Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var editor = new TextBox
            {
                Text = entry.Text,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontSize = 14,
                Padding = new Thickness(12),
                Style = (Style)owner.Resources["InlineEditStyle"],
                VerticalContentAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(editor, "日志内容");
            Body.Children.Add(editor);
            var status = new TextBlock { Foreground = Color("#93665E"), FontSize = 11, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(status, 1); Body.Children.Add(status);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var cancel = Button("取消", "取消编辑日志"); cancel.IsCancel = true; cancel.Click += delegate { DialogResult = false; };
            var save = Button("保存", "保存日志"); save.Background = Color("#3F7059"); save.Foreground = Brushes.White; save.Margin = new Thickness(8, 0, 0, 0);
            save.Click += delegate {
                if (journal.Edit(entry.Id, editor.Text)) DialogResult = true;
                else status.Text = journal.Error ?? "日志内容不能为空。";
            };
            actions.Children.Add(cancel); actions.Children.Add(save);
            Grid.SetRow(actions, 2); Body.Children.Add(actions);
            Loaded += delegate { editor.Focus(); editor.CaretIndex = editor.Text.Length; };
        }
    }

    public partial class MainWindow
    {
        int modalDepth;
        void ShowHistory()
        {
            if (finishActiveEdit != null) finishActiveEdit();
            ExpandDock();
            modalDepth++;
            try { new HistoryWindow(this, store, delegate { RenderTasks(); Save(); }, journal).ShowDialog(); }
            finally { modalDepth--; }
        }
        void Inform(string title, string message, bool feedback = false)
        {
            modalDepth++;
            try { DailyDialog.Info(this, title, message, feedback); } finally { modalDepth--; }
        }
        bool Confirm(string title, string message, string accept, string cancel, bool feedback = false)
        {
            modalDepth++;
            try { return DailyDialog.Confirm(this, title, message, accept, cancel, feedback); } finally { modalDepth--; }
        }
    }
}
