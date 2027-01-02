using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DaoGuide;

public partial class MainWindow : Window
{
    private readonly Guide guide = Guide.Load();
    private readonly string path = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DaoGuide", "progress.json");
    private readonly Progress progress;
    private readonly bool canSave;
    private string section = "Главная";
    private bool compact;
    private bool includeHidden;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            progress = Progress.Load(path);
            canSave = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            progress = new();
            Status.Text = "Ошибка чтения отметок. Изменения действуют до закрытия окна.";
        }
        guide.Hidden = progress.Hidden;
        foreach (var (id, name) in Guide.Sections.Prepend(new KeyValuePair<string,string>("Главная", "Главная"))
            .Append(new KeyValuePair<string,string>("Настройки", "Настройки")))
        {
            var button = Button(name, () => Select(id), "Menu");
            button.Tag = id;
            Menu.Children.Add(button);
        }
        Render();
    }

    private Button Button(string title, Action action, string? style = null)
    {
        var caption = new TextBlock { Text = title, FontSize = 16, TextWrapping = TextWrapping.Wrap };
        caption.SetResourceReference(TextBlock.ForegroundProperty, style == "Link" ? "Gold" : "Ink");
        var button = new Button { Content = caption };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        if (style != null) button.Style = (Style)FindResource(style);
        button.Click += (_, _) => action();
        return button;
    }

    private TextBlock Text(string text, string? style = null)
    {
        var block = new TextBlock { Text = text };
        if (style != null) block.Style = (Style)FindResource(style);
        return block;
    }

    private void Select(string name)
    {
        guide.Reset();
        section = name;
        Query.Clear();
        Render();
    }

    private void Open(string id, bool fromSearch = false)
    {
        if (!guide.Open(id, fromSearch && includeHidden)) return;
        Query.Clear();
        Render();
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length > 0) Query.Clear();
        else if (guide.Back()) Render();
        else Select("Главная");
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }

    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if (e.Key == Key.System && e.SystemKey == Key.Left) Back(sender, e);
        else if (e.Key == Key.Escape && Query.Text.Length > 0) Query.Clear();
        else return;
        e.Handled = true;
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        bool narrow = ActualWidth < 960;
        if (compact == narrow) return;
        compact = narrow;
        CompactMenu.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }

    private void ToggleMenu(object sender, RoutedEventArgs e)
    {
        Sidebar.Visibility = Sidebar.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (Sidebar.IsVisible) Menu.Children[0].Focus();
    }

    private void Render()
    {
        Sidebar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Page.Children.Clear();
        Scroll.ScrollToTop();
        var current = guide.Current;
        var query = Query.Text.Trim();
        SpoilerStatus.Text = guide.AllowSpoilers && guide.Stage != null
            ? (progress.Hidden.Contains("route") ? "Разрешён выбранный этап" : "Детали: " + (guide.RouteStages.FirstOrDefault(s => s.Id == guide.Stage)?.Title ?? "выбранный этап"))
            : "Спойлеры скрыты";
        foreach (Button button in Menu.Children)
        {
            button.Visibility = progress.Hidden.Contains((string)button.Tag) || ((string)button.Tag == "route" && guide.RouteStages.Count == 0)
                ? Visibility.Collapsed : Visibility.Visible;
            bool selected = query.Length == 0 && (string)button.Tag == (current?.Group ?? section);
            button.SetResourceReference(BackgroundProperty, selected ? "Wine" : "TransparentBrush");
            button.SetResourceReference(BorderBrushProperty, selected ? "Gold" : "TransparentBrush");
        }

        if (query.Length > 0)
        {
            var hidden = new CheckBox { Content = "Искать среди скрытых разделов", IsChecked = includeHidden };
            hidden.Checked += (_, _) => { includeHidden = true; Render(); };
            hidden.Unchecked += (_, _) => { includeHidden = false; Render(); };
            Page.Children.Add(hidden);
            List("Результаты поиска", guide.Search(query, includeHidden), true);
        }
        else if (current != null) ShowArticle(current);
        else if (section == "Главная") Home();
        else if (section == "Настройки") Settings();
        else if (section == "route") RoutePage();
        else if (section == "favorites") List(Guide.Sections[section], guide.Favorites(progress.Favorites));
        else List(Guide.Sections[section], guide.Search("").Where(a => a.Group == section));
    }

    private void Settings()
    {
        Page.Children.Add(Text("Настройки", "Heading"));
        Page.Children.Add(Text("Скрыть разделы", "Subheading"));
        Page.Children.Add(Text("Скрытые разделы исчезнут из меню, главной и обычного поиска. Отметки сохранятся. В результатах поиска можно включить скрытые разделы."));
        foreach (var (id, name) in Guide.Sections)
        {
            var box = Mark(name, progress.Hidden, id);
            System.Windows.Automation.AutomationProperties.SetName(box, "Скрыть " + name);
            box.Checked += (_, _) => Render();
            box.Unchecked += (_, _) => Render();
            Page.Children.Add(box);
        }
        if (guide.RouteStages.Count > 0) SpoilerControls("Настройки");
        Page.Children.Add(Text("Поиск по скрытым разделам не разрешает сюжетные детали.", "Subheading"));
    }

    private void List(string heading, IEnumerable<Article> articles, bool search = false)
    {
        Page.Children.Add(Text(heading, "Heading"));
        int before = Page.Children.Count;
        foreach (var article in articles)
        {
            var link = Button(article.Title, () => Open(article.Id, search));
            link.Margin = new Thickness(0, 12, 0, 0);
            Page.Children.Add(link);
        }
        if (Page.Children.Count == before)
            Page.Children.Add(Text(heading == "Избранное" ? "Добавьте статью в избранное на её странице." : "Ничего не найдено."));
    }

    private void Home()
    {
        var hero = new StackPanel();
        hero.Children.Add(new TextBlock { Text = "К О Д Е К С   С Е Р О Г О   С Т Р А Ж А",
            FontSize = 13, Foreground = (Brush)FindResource("Gold"), Margin = new Thickness(0,0,0,8) });
        var title = Text("Dragon Age: Origins", "Heading");
        title.FontSize = compact ? 30 : 44;
        title.LineHeight = 54;
        hero.Children.Add(title);
        var setup = Button("Начать с установки", () => Open("setup"));
        setup.SetResourceReference(BackgroundProperty, "Wine");
        setup.HorizontalAlignment = HorizontalAlignment.Left;
        setup.Margin = new Thickness(0, 22, 0, 0);
        ((TextBlock)setup.Content).FontSize = 19;
        setup.Padding = new Thickness(22, 14, 22, 14);
        if (!progress.Hidden.Contains("setup")) hero.Children.Add(setup);
        if (!progress.Hidden.Contains("route") && guide.RouteStages.Count > 0)
        {
            var route = Button("Открыть маршрут Origins", () => Select("route"));
            route.Margin = new Thickness(0, 10, 0, 0);
            route.HorizontalAlignment = HorizontalAlignment.Left;
            hero.Children.Add(route);
        }
        var frame = new Border
        {
            Child = hero, Padding = new Thickness(32, compact ? 20 : 42, 32, compact ? 20 : 42),
            BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 18)
        };
        frame.SetResourceReference(BorderBrushProperty, "Bronze");
        frame.SetResourceReference(BackgroundProperty, "Banner");
        var banner = new Grid();
        banner.Children.Add(frame);
        if (!compact)
        {
            var ornament = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("Ornament"), Stroke = (Brush)FindResource("Bronze"),
                StrokeThickness = 1.5, Stretch = Stretch.Uniform, Width = 180, Height = 180,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,0,44,18),
                IsHitTestVisible = false
            };
            banner.Children.Add(ornament);
        }
        Page.Children.Add(banner);

        var cards = new System.Windows.Controls.Primitives.UniformGrid { Columns = compact ? 1 : 3 };
        foreach (var article in guide.Search("").Where(a => a.Id is "classes" or "attributes" or "tactics"))
        {
            var link = Button(article.Title, () => Open(article.Id));
            link.Margin = new Thickness(3);
            link.HorizontalContentAlignment = HorizontalAlignment.Center;
            link.MinHeight = compact ? 48 : 132;
            var caption = (TextBlock)link.Content;
            caption.TextAlignment = TextAlignment.Center;
            caption.FontFamily = new FontFamily("Georgia");
            caption.FontSize = 20;
            if (!compact)
            {
                var panel = new StackPanel();
                var symbol = new TextBlock
                {
                    Text = article.Id switch { "classes" => "⚔", "attributes" => "⚖", _ => "♞" },
                    FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 38, LineHeight = 48,
                    TextAlignment = TextAlignment.Center, Foreground = (Brush)FindResource("Gold"),
                    Margin = new Thickness(0,0,0,8)
                };
                panel.Children.Add(symbol);
                link.Content = panel;
                panel.Children.Add(caption);
            }
            cards.Children.Add(link);
        }
        if (cards.Children.Count > 0) Page.Children.Add(cards);
        if (!progress.Hidden.Contains("tactics"))
        {
            Page.Children.Add(Text("Перед первым боем", "Subheading"));
            Page.Children.Add(Text("Поставьте игру на паузу, выберите общую цель для отряда и проверьте, кто сможет вылечить раненого союзника."));
        }
        if (!progress.Hidden.Contains("setup"))
            Page.Children.Add(Button("Скриншоты игры в Steam ↗", () => External(guide.Search("").First(a => a.Id == "setup").Sources[0].Url!), "Link"));
    }

    private void ShowArticle(Article article)
    {
        if (article.Id != "setup") Page.Children.Add(Text(article.Title, "Heading"));
        Page.Children.Add(Mark("В избранное", progress.Favorites, article.Id));
        RouteArticleNavigation(article);
        if (article.Id == "setup") { ShowPreparation(); return; }
        foreach (var block in article.Blocks)
        {
            Page.Children.Add(Text(block.Title, "Subheading"));
            Page.Children.Add(Text(block.Text));
        }
        if (article.Checklist != null) Page.Children.Add(Text("Чек-лист", "Subheading"));
        foreach (var item in article.Checklist ?? [])
        {
            Page.Children.Add(Mark(item.Text, progress.Checked, item.Id));
        }
        Page.Children.Add(Text("Источники", "Subheading"));
        foreach (var source in article.Sources)
        {
            if (source.Url == null) Page.Children.Add(Text(source.Name));
            else Page.Children.Add(Button(source.Name + " ↗", () => External(source.Url), "Link"));
        }
        foreach (var target in guide.LinksFor(article))
            Page.Children.Add(Button(target.Title + " →", () => Open(target.Id), "Link"));
    }

    private CheckBox Mark(string title, HashSet<string> items, string id)
    {
        var box = new CheckBox { Content = Text(title), IsChecked = items.Contains(id) };
        box.Checked += (_, _) => Save(items, id, true);
        box.Unchecked += (_, _) => Save(items, id, false);
        return box;
    }

    private void Save(HashSet<string> items, string id, bool enabled)
    {
        if (enabled) items.Add(id);
        else items.Remove(id);
        if (!canSave) return;
        try
        {
            progress.Save(path);
            Status.Text = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "Не удалось записать отметки. Проверьте доступ к локальной папке.";
        }
    }

    private void External(string url)
    {
        if (!Guide.IsAllowed(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Status.Text = "Не удалось открыть браузер."; }
    }
}
