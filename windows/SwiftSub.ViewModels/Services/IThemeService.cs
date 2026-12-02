using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Services;

public interface IThemeService
{
    ThemeMode CurrentTheme { get; }
    void ApplyTheme(ThemeMode mode);
}

public sealed class NullThemeService : IThemeService
{
    public ThemeMode CurrentTheme { get; private set; } = ThemeMode.System;

    public void ApplyTheme(ThemeMode mode) => CurrentTheme = mode;
}
