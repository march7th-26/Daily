using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace DailyTodo
{
    public partial class MainWindow : Window
    {
        readonly TodoStore store;
        readonly JournalStore journal;
        QuickNoteWindow quickNote;
        readonly TextBox input;
        readonly StackPanel rows;
        readonly ToggleButton pin;
        readonly DispatcherTimer dateTimer;
        bool saveFailed;
        Action finishActiveEdit;
        TodoItem draggedItem;
        readonly HashSet<string> expandedTasks = new HashSet<string>();
        string addingSubtaskId;
        System.Windows.Forms.NotifyIcon tray;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr h, int command);

        void AddResizeEdges()
        {
            var body = (UIElement)Content;
            Content = null;
            var outer = new Grid();
            outer.Children.Add(body);
            Content = outer;
            for (int direction = 1; direction <= 8; direction++)
            {
                int d = direction;
                bool left = d == 1 || d == 4 || d == 7;
                bool right = d == 2 || d == 5 || d == 8;
                bool top = d == 3 || d == 4 || d == 5;
                bool bottom = d == 6 || d == 7 || d == 8;
                var edge = new Border { Background = Brushes.Transparent, Margin = new Thickness(10),
                    HorizontalAlignment = left ? HorizontalAlignment.Left : right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                    VerticalAlignment = top ? VerticalAlignment.Top : bottom ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                    Cursor = d <= 2 ? Cursors.SizeWE : d == 3 || d == 6 ? Cursors.SizeNS : d == 4 || d == 8 ? Cursors.SizeNWSE : Cursors.SizeNESW };
                if (left || right) edge.Width = 8;
                if (top || bottom) edge.Height = 8;
                edge.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                    ReleaseCapture();
                    SendMessage(new System.Windows.Interop.WindowInteropHelper(this).Handle, 0x112, new IntPtr(0xF000 + d), IntPtr.Zero);
                    e.Handled = true;
                };
                outer.Children.Add(edge);
            }
        }

        T Part<T>(string name) where T : FrameworkElement { return (T)FindName(name); }

        public MainWindow(TodoStore store, bool onlineQuotes = true)
        {
            this.store = store;
            journal = new JournalStore(Path.Combine(Path.GetDirectoryName(store.FilePath), "journal.xml"));
            Window view;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DailyTodo.MainWindow.xaml"))
                view = (Window)XamlReader.Load(stream);
            Resources = view.Resources;
            var content = view.Content;
            view.Content = null;
            Content = content;
            NameScope.SetNameScope(this, NameScope.GetNameScope(view));
            Title = view.Title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            AddResizeEdges();
            FontFamily = view.FontFamily;
            FontSize = view.FontSize;
            Foreground = view.Foreground;
            MinWidth = 340;
            MinHeight = 400;
            Width = Finite(store.Data.Width) ? Math.Max(MinWidth, Math.Min(store.Data.Width, SystemParameters.WorkArea.Width)) : 390;
            Height = Finite(store.Data.Height) ? Math.Max(MinHeight, Math.Min(store.Data.Height, SystemParameters.WorkArea.Height)) : 540;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Finite(store.Data.Left) && Finite(store.Data.Top))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(store.Data.Left, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width));
                Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(store.Data.Top, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height));
            }

            input = Part<TextBox>("TaskInput");
            rows = Part<StackPanel>("TaskRows");
            pin = Part<ToggleButton>("PinButton");
            pin.IsChecked = store.Data.Pinned;
            InitializeResponsiveLayout();
            Topmost = store.Data.Pinned;
            UpdatePin();
            pin.Checked += PinChanged;
            pin.Unchecked += PinChanged;
            Part<Button>("CloseButton").Click += delegate { Close(); };
            Part<Button>("MinimizeButton").Click += delegate { ShowWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, 0); };
            Part<Grid>("TitleBar").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                DependencyObject target = e.OriginalSource as DependencyObject;
                while (target != null)
                {
                    if (target is ButtonBase) return;
                    target = VisualTreeHelper.GetParent(target);
                }
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    Undock();
                    if (WindowState == WindowState.Maximized)
                    {
                        double fraction = Math.Max(0, Math.Min(1, e.GetPosition(this).X / ActualWidth));
                        Point cursor = PointToScreen(e.GetPosition(this));
                        double restoredWidth = RestoreBounds.Width;
                        WindowState = WindowState.Normal;
                        Point local = PointFromScreen(cursor);
                        Left += local.X - restoredWidth * fraction;
                        Top += local.Y - 24;
                    }
                    Size beforeDrag = new Size(ActualWidth, ActualHeight);
                    DragMove();
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { TryDock(beforeDrag); }));
                }
            };
            Part<Button>("AddButton").Click += delegate { AddTask(); };
            Part<Button>("QuickNoteButton").Click += delegate { ShowQuickNote(); };
            Part<Button>("HistoryButton").Click += delegate { ShowHistory(); };
            input.TextChanged += delegate { Part<TextBlock>("InputHint").Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            input.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { AddTask(); e.Handled = true; } };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { input.Focus(); e.Handled = true; } };
            Closing += OnClosing;
            Loaded += delegate { input.Focus(); };
            dateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            dateTimer.Tick += async delegate { UpdateDate(); await RefreshDailyContentAsync(); };
            dateTimer.Start();
            Closed += delegate { dateTimer.Stop(); };
            tray = new System.Windows.Forms.NotifyIcon { Text = "Daily", Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location), Visible = true };
            InitializeDocking();
            Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(tray.Icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            Action restore = delegate { ExpandDock(); ShowWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, 9); Activate(); };
            tray.DoubleClick += delegate { restore(); };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("显示待办", null, delegate { restore(); });
            menu.Items.Add("速记", null, delegate { ShowQuickNote(); });
            InitializeUpdates(menu, onlineQuotes);
            menu.Items.Add("退出", null, delegate { Close(); });
            tray.ContextMenuStrip = menu;
            Closed += delegate { tray.Visible = false; tray.Icon.Dispose(); tray.Dispose(); menu.Dispose(); };
            UpdateDate();
            RenderTasks();
            InitializeQuote(onlineQuotes);
            // XamlReader creates a temporary Window registered with Application.
            // Release it after transferring its content so closing this window exits.
            view.Close();
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

        void InitializeResponsiveLayout()
        {
            var surface = Part<Border>("WindowSurface");
            var shadow = surface.Effect;
            Action refresh = delegate {
                bool maximized = WindowState == WindowState.Maximized;
                surface.Margin = new Thickness(maximized ? 0 : 12);
                surface.CornerRadius = new CornerRadius(maximized ? 0 : 20);
                surface.BorderThickness = new Thickness(maximized ? 0 : 1);
                surface.Effect = maximized ? null : shadow;
                var destination = Part<StackPanel>(maximized || ActualWidth >= 700 ? "WindowButtons" : "UtilityButtons");
                var parent = (Panel)pin.Parent;
                if (parent != destination) { parent.Children.Remove(pin); destination.Children.Insert(0, pin); }
            };
            StateChanged += delegate { refresh(); };
            SizeChanged += delegate { refresh(); };
            refresh();
        }

        void UpdateDate()
        {
            Part<TextBlock>("DateLabel").Text = DateTime.Now.ToString("M月d日 · dddd", CultureInfo.GetCultureInfo("zh-CN"));
        }

        void UpdatePin() { pin.ToolTip = Topmost ? "已置顶 · 点击取消" : "点击置顶到其他窗口之上"; }
        void PinChanged(object sender, RoutedEventArgs e)
        {
            Topmost = pin.IsChecked == true;
            store.Data.Pinned = Topmost;
            UpdatePin();
            Save();
        }

        void AddTask()
        {
            if (!store.Add(input.Text)) { input.Focus(); return; }
            input.Clear();
            RenderTasks();
            Save();
            Part<ScrollViewer>("TaskScroller").ScrollToEnd();
            input.Focus();
        }

        internal void RenderTasks()
        {
            if (finishActiveEdit != null) finishActiveEdit();
            rows.Children.Clear();
            foreach (var item in store.Data.Items.Where(t => !t.Archived))
            {
                bool expanded = expandedTasks.Contains(item.Id);
                bool adding = addingSubtaskId == item.Id;
                var row = new Grid { Margin = new Thickness(0, 5, 0, 5), Background = Brushes.Transparent };
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                var chevron = new Button { Width = 16, Height = 30, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 0, 0), ToolTip = expanded ? "收起子待办" : "展开子待办",
                    Content = new TextBlock { Text = expanded ? "▾" : "▸", FontSize = 10, Foreground = ThemedWindow.Color("#62746A") },
                    Visibility = item.Subtasks.Count == 0 && !adding ? Visibility.Collapsed : Visibility.Visible };
                Grid.SetColumn(chevron, 0);
                AutomationProperties.SetName(chevron, (expanded ? "收起子待办：" : "展开子待办：") + item.Text);
                chevron.Click += delegate {
                    if (expandedTasks.Contains(item.Id)) expandedTasks.Remove(item.Id);
                    else expandedTasks.Add(item.Id);
                    if (addingSubtaskId == item.Id) addingSubtaskId = null;
                    RenderTasks();
                };
                var circle = new ToggleButton { Style = (Style)Resources["CircleStyle"], IsChecked = item.Done, VerticalAlignment = VerticalAlignment.Top };
                Grid.SetColumn(circle, 1);
                AutomationProperties.SetName(circle, "完成状态：" + item.Text);
                var label = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 8, 4, 8), FontSize = 13 };
                Grid.SetColumn(label, 2);
                Action update = delegate
                {
                    label.TextDecorations = item.Done ? TextDecorations.Strikethrough : null;
                    label.Foreground = ThemedWindow.Color(item.Done ? "#778277" : "#293831");
                    circle.ToolTip = item.Done ? "标记为未完成" : "标记为已完成";
                };
                update();
                RoutedEventHandler toggle = delegate
                {
                    store.Toggle(item.Id);
                    update();
                    UpdateProgress();
                    Save();
                    if (item.Subtasks.Count > 0) RenderTasks();
                };
                circle.Checked += toggle;
                circle.Unchecked += toggle;
                var delete = new Button { Content = "×", FontSize = 17, Padding = new Thickness(0), Width = 26, Height = 30, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), ToolTip = "删除事项" };
                delete.Style = (Style)Resources["RowActionStyle"];
                AutomationProperties.SetName(delete, "删除：" + item.Text);
                Grid.SetColumn(delete, 5);
                delete.Click += delegate {
                    if (finishActiveEdit != null) finishActiveEdit();
                    if (item.Subtasks.Count > 0 && !Confirm("删除事项？", "此事项包含 " + item.Subtasks.Count + " 个子待办，将一并删除。", "删除", "取消")) return;
                    store.Delete(item.Id); expandedTasks.Remove(item.Id); RenderTasks(); Save(); input.Focus();
                };
                row.Children.Add(circle);
                row.Children.Add(label);
                var editor = new TextBox { Text = item.Text, MaxLength = 200, TextWrapping = TextWrapping.Wrap,
                    FontSize = 13, Margin = new Thickness(3, 3, 3, 3), Style = (Style)Resources["InlineEditStyle"],
                    VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
                    Foreground = Foreground };
                Grid.SetColumn(editor, 2);
                AutomationProperties.SetName(editor, "编辑待办事项");
                Button archive = null;
                label.ToolTip = "拖动调整顺序 · 双击编辑 · Enter 保存 · Esc 取消";
                Action<bool> finish = delegate(bool save) {
                    if (editor.Visibility != Visibility.Visible) return;
                    finishActiveEdit = null;
                    if (save && store.Edit(item.Id, editor.Text)) Save();
                    label.Text = item.Text;
                    editor.Visibility = Visibility.Collapsed;
                    label.Visibility = Visibility.Visible;
                    AutomationProperties.SetName(circle, "完成状态：" + item.Text);
                    AutomationProperties.SetName(delete, "删除：" + item.Text);
                    if (archive != null) AutomationProperties.SetName(archive, "归档：" + item.Text);
                };
                Action begin = delegate {
                    if (finishActiveEdit != null) finishActiveEdit();
                    editor.Text = item.Text;
                    label.Visibility = Visibility.Collapsed;
                    editor.Visibility = Visibility.Visible;
                    finishActiveEdit = delegate { finish(true); };
                    editor.Focus();
                    editor.SelectAll();
                };
                label.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                    if (e.ClickCount == 2) { begin(); e.Handled = true; }
                };
                circle.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.F2) { begin(); e.Handled = true; }
                };
                editor.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Enter || e.Key == Key.Escape) {
                        finish(e.Key == Key.Enter); circle.Focus(); e.Handled = true;
                    }
                };
                editor.LostKeyboardFocus += delegate { finish(true); };
                archive = new Button { Style = (Style)Resources["RowActionStyle"], Width = 26, Height = 30, Padding = new Thickness(0),
                    Margin = new Thickness(0, 3, 0, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = "归档到历史记录",
                    Content = new System.Windows.Shapes.Path { Width = 15, Height = 15, Stretch = Stretch.Uniform,
                        Data = Geometry.Parse("M 1,2 L 17,2 L 17,6 L 1,6 Z M 3,6 L 3,17 L 15,17 L 15,6 M 7,10 L 11,10"), Stroke = ThemedWindow.Color("#62746A"), StrokeThickness = 1.5 } };
                Grid.SetColumn(archive, 4);
                AutomationProperties.SetName(archive, "归档：" + item.Text);
                archive.Click += delegate { if (finishActiveEdit != null) finishActiveEdit(); store.Archive(item.Id); expandedTasks.Remove(item.Id); RenderTasks(); Save(); input.Focus(); };
                row.Children.Add(delete);
                row.Children.Add(editor);
                row.Children.Add(archive);
                row.Children.Add(chevron);
                var addSubtask = new Button { Style = (Style)Resources["RowActionStyle"], Width = 26, Height = 30, Padding = new Thickness(0),
                    Margin = new Thickness(0, 3, 0, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = "添加子待办",
                    Content = new TextBlock { Text = "+", FontSize = 17, Foreground = ThemedWindow.Color("#62746A") } };
                Grid.SetColumn(addSubtask, 3);
                AutomationProperties.SetName(addSubtask, "添加子待办：" + item.Text);
                addSubtask.Click += delegate {
                    if (finishActiveEdit != null) finishActiveEdit();
                    expandedTasks.Add(item.Id);
                    addingSubtaskId = item.Id;
                    RenderTasks();
                };
                row.Children.Add(addSubtask);
                var children = BuildSubtaskPanel(item, expanded, adding);
                Grid.SetRow(children, 1);
                Grid.SetColumn(children, 0);
                Grid.SetColumnSpan(children, 6);
                row.Children.Add(children);
                var card = new Border { Child = row, BorderBrush = ThemedWindow.Color("#ECEEE7"), BorderThickness = new Thickness(0, 0, 0, 1) };
                EnableReordering(card, label, item);
                rows.Children.Add(card);
            }
            Part<StackPanel>("EmptyState").Visibility = rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateProgress();
        }

        StackPanel BuildSubtaskPanel(TodoItem item, bool expanded, bool adding)
        {
            var panel = new StackPanel { Margin = new Thickness(52, 0, 4, 6), Visibility = expanded ? Visibility.Visible : Visibility.Collapsed };
            if (!expanded) return panel;
            if (!adding && item.Subtasks.Count > 0)
                panel.Children.Add(new TextBlock { Text = item.Subtasks.Count(s => s.Done) + " / " + item.Subtasks.Count,
                    FontSize = 10, Foreground = ThemedWindow.Color("#778277"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var child in item.Subtasks)
                panel.Children.Add(BuildSubtaskRow(item, child));
            if (adding)
            {
                var addRow = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var plus = new TextBlock { Text = "+", FontSize = 13, Foreground = ThemedWindow.Color("#778277"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(plus, 0);
                var field = new TextBox { MaxLength = 200, FontSize = 12, Padding = new Thickness(6, 4, 6, 4),
                    Style = (Style)Resources["InlineEditStyle"], VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(field, 1);
                AutomationProperties.SetName(field, "新的子待办事项");
                addRow.Children.Add(plus);
                addRow.Children.Add(field);
                panel.Children.Add(addRow);
                bool submitted = false;
                Action<bool> submit = delegate(bool keepOpen) {
                    if (submitted) return;
                    submitted = true;
                    string text = field.Text;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (!store.AddSubtask(item.Id, text)) { field.Focus(); return; }
                        Save();
                    }
                    addingSubtaskId = keepOpen ? item.Id : null;
                    RenderTasks();
                    if (keepOpen) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { FocusSubtaskInput(item.Id); }));
                };
                field.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Enter) { submit(true); e.Handled = true; }
                    else if (e.Key == Key.Escape) { addingSubtaskId = null; RenderTasks(); e.Handled = true; }
                };
                field.LostKeyboardFocus += delegate { if (addingSubtaskId == item.Id) submit(false); };
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { FocusSubtaskInput(item.Id); }));
            }
            return panel;
        }

        void FocusSubtaskInput(string parentId)
        {
            foreach (Border card in rows.Children)
            {
                var row = card.Child as Grid;
                if (row == null) continue;
                foreach (var node in row.Children)
                {
                    var panel = node as StackPanel;
                    if (panel == null) continue;
                    foreach (var element in panel.Children)
                    {
                        var grid = element as Grid;
                        if (grid == null) continue;
                        foreach (var inputNode in grid.Children)
                        {
                            var field = inputNode as TextBox;
                            if (field != null && AutomationProperties.GetName(field) == "新的子待办事项")
                            {
                                field.Focus();
                                return;
                            }
                        }
                    }
                }
            }
        }

        StackPanel BuildSubtaskRow(TodoItem parent, Subtask child)
        {
            var line = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            var check = new ToggleButton { Style = (Style)Resources["CircleStyle"], Width = 24, Height = 24, IsChecked = child.Done, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, "子待办完成状态：" + child.Text);
            var label = new TextBlock { Text = child.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 4, 4, 4), Foreground = ThemedWindow.Color(child.Done ? "#778277" : "#293831"),
                TextDecorations = child.Done ? TextDecorations.Strikethrough : null };
            Grid.SetColumn(label, 1);
            var delete = new Button { Content = "×", FontSize = 13, Width = 22, Height = 22, Padding = new Thickness(0),
                Style = (Style)Resources["RowActionStyle"], ToolTip = "删除子待办", VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(delete, "删除子待办：" + child.Text);
            Grid.SetColumn(delete, 2);
            RoutedEventHandler toggle = delegate {
                store.ToggleSubtask(parent.Id, child.Id);
                Save();
                RenderTasks();
            };
            check.Checked += toggle;
            check.Unchecked += toggle;
            delete.Click += delegate { store.DeleteSubtask(parent.Id, child.Id); Save(); RenderTasks(); };
            var editor = new TextBox { Text = child.Text, MaxLength = 200, FontSize = 12, Padding = new Thickness(6, 4, 6, 4),
                Style = (Style)Resources["InlineEditStyle"], Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(editor, 1);
            AutomationProperties.SetName(editor, "编辑子待办事项");
            Action<bool> finish = delegate(bool save) {
                if (editor.Visibility != Visibility.Visible) return;
                if (save && store.EditSubtask(parent.Id, child.Id, editor.Text)) Save();
                editor.Visibility = Visibility.Collapsed;
                label.Visibility = Visibility.Visible;
                if (save) RenderTasks();
                else { label.Text = child.Text; }
            };
            Action begin = delegate {
                editor.Text = child.Text;
                label.Visibility = Visibility.Collapsed;
                editor.Visibility = Visibility.Visible;
                editor.Focus();
                editor.SelectAll();
            };
            label.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ClickCount == 2) { begin(); e.Handled = true; }
            };
            editor.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter || e.Key == Key.Escape) { finish(e.Key == Key.Enter); e.Handled = true; }
            };
            editor.LostKeyboardFocus += delegate { finish(true); };
            grid.Children.Add(check);
            grid.Children.Add(label);
            grid.Children.Add(delete);
            grid.Children.Add(editor);
            line.Children.Add(grid);
            return line;
        }

        void EnableReordering(Border card, TextBlock label, TodoItem item)
        {
            Point? start = null;
            label.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                start = e.ClickCount == 1 ? (Point?)e.GetPosition(label) : null;
            };
            label.MouseMove += delegate(object sender, MouseEventArgs e) {
                if (!start.HasValue || e.LeftButton != MouseButtonState.Pressed || label.Visibility != Visibility.Visible) { start = null; return; }
                Vector delta = e.GetPosition(label) - start.Value;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                start = null;
                if (finishActiveEdit != null) finishActiveEdit();
                draggedItem = item;
                try { DragDrop.DoDragDrop(label, new DataObject("Daily.TaskMove", item.Id), DragDropEffects.Move); }
                finally { draggedItem = null; }
                e.Handled = true;
            };
            card.AllowDrop = true;
            Brush normal = card.BorderBrush;
            Action clear = delegate { card.BorderBrush = normal; card.BorderThickness = new Thickness(0, 0, 0, 1); };
            card.DragOver += delegate(object sender, DragEventArgs e) {
                e.Effects = draggedItem != null && draggedItem != item ? DragDropEffects.Move : DragDropEffects.None;
                if (e.Effects == DragDropEffects.Move)
                {
                    bool after = e.GetPosition(card).Y >= card.ActualHeight / 2;
                    card.BorderBrush = (Brush)Resources["Accent"];
                    card.BorderThickness = after ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
                    var scroller = Part<ScrollViewer>("TaskScroller");
                    double y = e.GetPosition(scroller).Y;
                    if (y < 28) scroller.LineUp();
                    else if (y > scroller.ActualHeight - 28) scroller.LineDown();
                }
                else clear();
                e.Handled = true;
            };
            card.DragLeave += delegate { clear(); };
            card.Drop += delegate(object sender, DragEventArgs e) {
                bool after = e.GetPosition(card).Y >= card.ActualHeight / 2;
                clear();
                e.Effects = DragDropEffects.None;
                if (draggedItem != null && store.Move(draggedItem.Id, item.Id, after))
                { e.Effects = DragDropEffects.Move; RenderTasks(); Save(); }
                e.Handled = true;
            };
        }

        void UpdateProgress()
        {
            int total = store.Data.Items.Count(t => !t.Archived);
            int done = store.Data.Items.Count(t => !t.Archived && t.Done);
            Part<TextBlock>("ProgressLabel").Text = total == 0 ? "今日，从容开始" : done == total ? "全部完成，做得很好！" : "已完成 " + done + " / " + total;
            Part<ProgressBar>("Progress").Value = total == 0 ? 0 : (double)done / total;
        }

        bool Save()
        {
            try
            {
                store.Save();
                saveFailed = false;
                Part<TextBlock>("SaveLabel").Text = "本机自动保存";
                Part<TextBlock>("SaveLabel").ToolTip = store.FilePath;
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)) throw;
                saveFailed = true;
                Part<TextBlock>("SaveLabel").Text = "保存失败";
                Part<TextBlock>("SaveLabel").ToolTip = ex.Message;
                return false;
            }
        }

        void ShowQuickNote()
        {
            if (finishActiveEdit != null) finishActiveEdit();
            if (quickNote != null && quickNote.IsVisible) { quickNote.Activate(); return; }
            quickNote = new QuickNoteWindow(this, journal);
            quickNote.Owner = null;
            quickNote.Closed += delegate { quickNote = null; };
            quickNote.Show();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (finishActiveEdit != null) finishActiveEdit();
            ExpandDock();
            Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            store.Data.Left = bounds.Left;
            store.Data.Top = bounds.Top;
            store.Data.Width = bounds.Width;
            store.Data.Height = bounds.Height;
            Save();
            if (pendingUpdate != null && !SaveBeforeUpdate())
            {
                e.Cancel = true;
                Inform("更新已取消", "待办数据未能保存或备份，已取消更新。请检查数据目录权限。");
                return;
            }
            if (saveFailed && !Confirm("更改尚未保存", "当前更改未能保存。仍要退出吗？\n数据位置：" + store.FilePath, "退出", "继续编辑")) e.Cancel = true;
        }
    }
}


