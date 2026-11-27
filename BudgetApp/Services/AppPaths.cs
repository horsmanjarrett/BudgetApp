namespace BudgetApp.Services;

/// <summary>
/// Where the app keeps its files. The databases are plain SQLite files, so nothing has to be installed.
/// Default: the user's own app-data folder (Windows: %LOCALAPPDATA%\BudgetApp; Mac: ~/Library/Application Support/BudgetApp).
/// Set "DataFolder" (appsettings.json, environment variable DataFolder, or --DataFolder "path") to keep them elsewhere,
/// e.g. on a USB stick.
/// </summary>
public static class AppPaths
{
    public static string DataFolder(IConfiguration config)
    {
        var folder = config["DataFolder"];
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "BudgetApp");
        folder = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public const string RealFile = "Budget.db", DemoFile = "Budget_Demo.db";
}
