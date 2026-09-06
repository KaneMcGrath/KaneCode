using System.IO;
using System.Windows;
using KaneCode.Services;
using Microsoft.Win32;

namespace KaneCode.Controls;

public partial class CloneRepositoryWindow : Window
{
    internal string? RepositoryUrl { get; private set; }
    internal string? DestinationPath { get; private set; }
    private bool _projectNameWasEdited;
    private bool _settingGeneratedProjectName;

    public CloneRepositoryWindow()
    {
        InitializeComponent();
        DestinationTextBox.Text = GeneralSettingsManager.LoadDefaultProjectFolder();
        UrlTextBox.TextChanged += UrlTextBox_TextChanged;
        UpdateProjectPathPreview();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new OpenFolderDialog
        {
            Title = "Select Project Location",
            InitialDirectory = DestinationTextBox.Text
        };

        if (dialog.ShowDialog() == true)
        {
            DestinationTextBox.Text = dialog.FolderName;
            UpdateProjectPathPreview();
        }
    }

    private void UrlTextBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (!_projectNameWasEdited)
        {
            string repositoryName = GetRepositoryName(UrlTextBox.Text);
            if (!string.IsNullOrWhiteSpace(repositoryName))
            {
                _settingGeneratedProjectName = true;
                ProjectNameTextBox.Text = repositoryName;
                _settingGeneratedProjectName = false;
            }
        }

        UpdateProjectPathPreview();
    }

    private void ProjectNameTextBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingGeneratedProjectName)
        {
            _projectNameWasEdited = true;
        }

        UpdateProjectPathPreview();
    }

    private void DestinationTextBox_TextChanged(object sender, RoutedEventArgs e)
    {
        UpdateProjectPathPreview();
    }

    private void UpdateProjectPathPreview()
    {
        string location = DestinationTextBox?.Text.Trim() ?? string.Empty;
        string projectName = ProjectNameTextBox?.Text.Trim() ?? string.Empty;
        ProjectPathTextBlock.Text = string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(projectName)
            ? string.Empty
            : Path.Combine(location, projectName);
    }

    private static string GetRepositoryName(string url)
    {
        string value = url.Trim().TrimEnd('/');
        int separatorIndex = value.LastIndexOf('/');
        string name = separatorIndex >= 0 ? value[(separatorIndex + 1)..] : value;
        return name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private void Clone_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlTextBox.Text.Trim();
        string location = DestinationTextBox.Text.Trim();
        string projectName = ProjectNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(projectName))
        {
            MessageBox.Show(this, "Repository URL, project name, and location are required.", "Clone Repository", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (projectName is "." or ".." || projectName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || projectName.Contains(Path.DirectorySeparatorChar) || projectName.Contains(Path.AltDirectorySeparatorChar))
        {
            MessageBox.Show(this, "Project name must be a single valid folder name.", "Clone Repository", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        RepositoryUrl = url;
        DestinationPath = Path.Combine(location, projectName);
        DialogResult = true;
    }
}
