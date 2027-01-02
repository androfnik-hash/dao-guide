using System.Windows;
using System.Windows.Controls;

namespace DaoGuide;

public partial class MainWindow
{
    private string? spoilerFocus;

    private void ResetSpoilerView(string destination, string? focus = null)
    {
        // Guide setters clear all article history; clear any stale query and hidden-search opt-in.
        spoilerFocus = focus;
        section = destination;
        includeHidden = false;
        Query.Clear();
        Render();
    }

    private void SpoilerControls(string destination)
    {
        Page.Children.Add(Text("Сюжетные детали", "Subheading"));
        Page.Children.Add(Text("Открытые планы и их отметки доступны всегда. Для сюжетных деталей нужны два отдельных действия: разрешить их и явно выбрать один этап. При новом запуске детали снова скрыты. Смена этапа или отключение очищают текущий просмотр и поиск, но не отметки."));
        var global = new CheckBox { Content = Text("Разрешить сюжетные детали"), IsChecked = guide.AllowSpoilers };
        System.Windows.Automation.AutomationProperties.SetName(global, "Разрешить сюжетные детали");
        global.Checked += (_, _) => { guide.AllowSpoilers = true; ResetSpoilerView(destination, "global"); };
        global.Unchecked += (_, _) => { guide.AllowSpoilers = false; ResetSpoilerView(destination, "global"); };
        Page.Children.Add(global);

        var stages = guide.RouteStages;
        var scope = new ComboBox
        {
            FontSize = 16, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 6),
            Foreground = SystemColors.ControlTextBrush, ItemTemplate = (DataTemplate)FindResource("ChoiceText"),
            IsEnabled = guide.AllowSpoilers
        };
        System.Windows.Automation.AutomationProperties.SetName(scope, "Этап сюжетных деталей");
        scope.Items.Add("Не выбран");
        foreach (var route in stages) scope.Items.Add(route.Title);
        scope.SelectedIndex = 0;
        for (int i = 0; i < stages.Count; i++)
            if (stages[i].Id == guide.Stage) { scope.SelectedIndex = i + 1; break; }
        scope.SelectionChanged += (_, _) =>
        {
            int index = scope.SelectedIndex - 1;
            guide.Stage = index >= 0 && index < stages.Count ? stages[index].Id : null;
            ResetSpoilerView(destination, "scope");
        };
        Page.Children.Add(Text("Только для этапа:"));
        Page.Children.Add(scope);
        var focus = spoilerFocus;
        spoilerFocus = null;
        if (focus != null)
            _ = Dispatcher.BeginInvoke(new Action(() => { if (focus == "scope" && scope.IsEnabled) scope.Focus(); else global.Focus(); }));
        if (guide.AllowSpoilers && guide.Stage != null)
            Page.Children.Add(Text("Разрешены только детали выбранного этапа. Другие этапы остаются закрыты."));
    }

    private void RoutePage()
    {
        Page.Children.Add(Text("Маршрут Origins", "Heading"));
        if (progress.Hidden.Contains("route") || guide.RouteStages.Count == 0)
        {
            Page.Children.Add(Text("Раздел маршрута скрыт или пока не доступен."));
            return;
        }
        Page.Children.Add(Text("Последовательные этапы прохождения. В каждом есть открытый план и чек-лист без раскрытия сюжетных решений. Можно открывать этапы в любом порядке; отметки сохраняются отдельно."));
        SpoilerControls("route");
        Page.Children.Add(Text("Этапы маршрута", "Subheading"));
        foreach (var stage in guide.RouteStages)
        {
            var card = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
            var button = Button(stage.Title, () => Open(stage.PublicArticleId));
            card.Children.Add(button);
            var completion = guide.RouteProgress(stage.Id, progress.Checked);
            if (completion is { Total: > 0 })
                card.Children.Add(Text($"Открытые отметки: {completion.Checked}/{completion.Total}"));
            Page.Children.Add(card);
        }
    }

    private void RouteArticleNavigation(Article article)
    {
        var stage = guide.StageForArticle(article.Id);
        if (stage == null) return;
        if (progress.Hidden.Contains("route"))
        {
            if (article.Stage != null)
                Page.Children.Add(Button("Скрыть сюжетные детали", () =>
                {
                    guide.AllowSpoilers = false;
                    ResetSpoilerView("Главная");
                }));
            return;
        }
        var list = guide.RouteStages;
        int index = -1;
        for (int i = 0; i < list.Count; i++) if (list[i].Id == stage.Id) { index = i; break; }
        Page.Children.Add(Button("К списку этапов", () => Select("route"), "Link"));
        if (index > 0) Page.Children.Add(Button("Предыдущий этап · " + list[index - 1].Title, () => Open(list[index - 1].PublicArticleId), "Link"));
        if (index >= 0 && index + 1 < list.Count) Page.Children.Add(Button("Следующий этап · " + list[index + 1].Title, () => Open(list[index + 1].PublicArticleId), "Link"));
        if (article.Stage != null)
        {
            Page.Children.Add(Text("Сюжетные детали разрешены только для этого этапа."));
            Page.Children.Add(Button("Вернуться к открытому плану", () => Open(stage.PublicArticleId), "Link"));
            Page.Children.Add(Button("Скрыть сюжетные детали", () =>
            {
                guide.AllowSpoilers = false;
                ResetSpoilerView("route");
            }));
            return;
        }
        if (stage.SpoilerArticleId == null) return;
        if (guide.AllowSpoilers && guide.Stage == stage.Id)
        {
            Page.Children.Add(Button("Открыть сюжетные детали этого этапа", () => Open(stage.SpoilerArticleId)));
        }
        else if (guide.AllowSpoilers)
        {
            Page.Children.Add(Button("Разрешить детали только этого этапа", () =>
            {
                guide.Stage = stage.Id;
                section = "route";
                includeHidden = false;
                Query.Clear();
                Open(stage.PublicArticleId);
            }));
        }
        else
        {
            Page.Children.Add(Text("Сюжетные детали скрыты."));
            Page.Children.Add(Button("Настроить сюжетные детали маршрута", () => Select("route"), "Link"));
        }
    }
}
