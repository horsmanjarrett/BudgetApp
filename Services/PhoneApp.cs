namespace BudgetApp.Services;

/// <summary>The Android app's install file, built from the BudgetPhone project next to this one.</summary>
public static class PhoneApp
{
    /// <summary>Where the build script puts the APK: the "Downloads" folder of this app.</summary>
    public static string? ApkPath(IWebHostEnvironment env)
    {
        var path = Path.Combine(env.ContentRootPath, "Downloads", "Budget.apk");
        return File.Exists(path) ? path : null;
    }
}
