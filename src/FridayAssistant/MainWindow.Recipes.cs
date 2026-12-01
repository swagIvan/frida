using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace FridayAssistant;

public partial class MainWindow
{
    private CustomRecipe[] _customCommands = [];
    private readonly ObservableCollection<AliasDraft> _customAliasDrafts = new();

    private sealed class AliasDraft(string text)
    {
        public string Text { get; set; } = text;
    }

    private void InitializeRecipeEditor()
    {
        CustomAliasRows.ItemsSource = _customAliasDrafts;
        PopulateCustomRecipe(null);
    }

    private void ReadRecipeSettings(AppSettings settings)
    {
        // Retain the original data if previously stored settings cannot be validated.
        _recipeText = settings.Recipes ?? "";
        _customCommands = settings.CustomCommands ?? [];
        RecipeBox.Text = _recipeText;
        var (advanced, commands) = CustomRecipeCatalog.ImportLegacy(_recipeText, settings.CustomCommands);
        var index = CustomRecipeCatalog.BuildIndex(advanced, commands);
        _recipeText = advanced;
        _customCommands = commands;
        _recipes = index;
        RecipeBox.Text = _recipeText;
        RefreshRecipeList();
    }

    private void RefreshRecipeList(CustomRecipe? selected = null)
    {
        CustomCommandList.ItemsSource = _customCommands;
        CustomCommandList.SelectedItem = selected;
        RecipeListLabel.Text = _customCommands.Length == 0 ? "Сохранённых команд пока нет." : "Сохранённые команды";
        CustomCommandList.Visibility = _customCommands.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PopulateCustomRecipe(selected);
    }

    private void PopulateCustomRecipe(CustomRecipe? recipe)
    {
        CustomPhraseBox.Text = recipe?.Phrase ?? "";
        CustomTargetBox.Text = recipe?.Target ?? "";
        _customAliasDrafts.Clear();
        foreach (string alias in recipe?.Aliases ?? []) _customAliasDrafts.Add(new AliasDraft(alias));
        if (_customAliasDrafts.Count == 0) _customAliasDrafts.Add(new AliasDraft(""));
        DeleteCustomCommandButton.IsEnabled = recipe is not null;
        RecipeEditorStatus.Text = "";
    }

    private void CustomCommand_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        PopulateCustomRecipe(CustomCommandList.SelectedItem as CustomRecipe);

    private void NewCustomCommand_Click(object sender, RoutedEventArgs e)
    {
        CustomCommandList.SelectedItem = null;
        PopulateCustomRecipe(null);
        CustomPhraseBox.Focus();
    }

    private void ChooseCustomFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбери ярлык или программу",
            Filter = "Ярлыки и программы (*.lnk;*.exe)|*.lnk;*.exe",
            DereferenceLinks = false,
            CheckFileExists = true,
            DefaultDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (dialog.ShowDialog(this) == true) CustomTargetBox.Text = dialog.FileName;
    }

    private void ChooseCustomFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выбери папку" };
        if (dialog.ShowDialog(this) == true) CustomTargetBox.Text = dialog.FolderName;
    }

    private void AddCustomAlias_Click(object sender, RoutedEventArgs e)
    {
        if (_customAliasDrafts.Count < 24) _customAliasDrafts.Add(new AliasDraft(""));
        else RecipeEditorStatus.Text = "В одной команде можно добавить до 24 дополнительных фраз.";
    }

    private void RemoveCustomAlias_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AliasDraft alias }) _customAliasDrafts.Remove(alias);
    }

    private async void SaveCustomCommand_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var recipe = CustomRecipeCatalog.Create(CustomPhraseBox.Text, CustomTargetBox.Text,
                _customAliasDrafts.Select(alias => alias.Text), WakeWord);
            var updated = _customCommands.ToList();
            if (CustomCommandList.SelectedItem is CustomRecipe current) updated[updated.IndexOf(current)] = recipe;
            else updated.Add(recipe);
            await ApplyCustomCommandsAsync(updated.ToArray(), recipe, "Команда сохранена");
        }
        catch (FormatException ex) { RecipeEditorStatus.Text = ex.Message; }
    }

    private async void DeleteCustomCommand_Click(object sender, RoutedEventArgs e)
    {
        if (CustomCommandList.SelectedItem is not CustomRecipe recipe) return;
        try
        {
            await ApplyCustomCommandsAsync(_customCommands.Where(entry => !ReferenceEquals(entry, recipe)).ToArray(),
                null, "Команда удалена");
        }
        catch (FormatException ex) { RecipeEditorStatus.Text = ex.Message; }
    }

    private async Task ApplyCustomCommandsAsync(CustomRecipe[] entries, CustomRecipe? selected, string message)
    {
        var updated = CustomRecipeCatalog.BuildIndex(_recipeText, entries);
        var previous = _customCommands;
        _customCommands = entries;
        if (!SaveSettings())
        {
            _customCommands = previous;
            RecipeEditorStatus.Text = "Не удалось сохранить изменения. Попробуй ещё раз.";
            return;
        }
        _recipes = updated;
        RefreshRecipeList(selected);
        RecipeEditorStatus.Text = message;
        if (_isListening && !_closing)
        {
            StopListening();
            await StartListeningAsync();
        }
    }
}
