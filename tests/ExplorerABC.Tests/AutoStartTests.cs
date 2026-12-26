namespace ExplorerABC.Tests;

/// <summary>
/// Tests for the per-user autostart switch. They use an in-memory store, so they never touch the
/// real HKCU Run key (unit tests may run under a low-integrity process in CI/sandboxes).
/// The tray toggle against the real Run key is verified manually in the app.
/// </summary>
public sealed class AutoStartTests
{
    private const string TestCommand = "\"C:\\Program Files\\ExplorerABC\\ExplorerABC.exe\"";
    private readonly FakeAutoStartStore _store = new();
    private readonly AutoStartService _service;

    public AutoStartTests()
    {
        _service = new AutoStartService(@"Software\ExplorerABC-Tests\unit", TestCommand, _store);
    }

    [Fact]
    public void Quote_WrapsPathInDoubleQuotes()
    {
        Assert.Equal("\"C:\\Apps\\ExplorerABC.exe\"", AutoStartService.Quote(@"C:\Apps\ExplorerABC.exe"));
    }

    [Fact]
    public void Quote_TrimsWhitespaceAndExistingQuotes()
    {
        Assert.Equal("\"C:\\Apps\\ExplorerABC.exe\"", AutoStartService.Quote("  \"C:\\Apps\\ExplorerABC.exe\"  "));
    }

    [Fact]
    public void Quote_EmptyPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => AutoStartService.Quote("  "));
    }

    [Fact]
    public void BuildCommand_QuotesCurrentExecutable()
    {
        string command = AutoStartService.BuildCommand();

        // In the test host this is the testhost exe; in the app it is ExplorerABC.exe or an
        // apphost/dotnet pair. Every token must be quoted so paths with spaces survive the Run key.
        Assert.StartsWith("\"", command, StringComparison.Ordinal);
        Assert.Contains("\"", command[1..], StringComparison.Ordinal);
        Assert.DoesNotContain("  ", command, StringComparison.Ordinal);
    }

    [Fact]
    public void IsEnabled_WhenValueMissing_IsFalse()
    {
        Assert.False(_service.IsEnabled());
    }

    [Fact]
    public void SetEnabled_True_WritesCommandUnderConfiguredKey()
    {
        bool result = _service.SetEnabled(true);

        Assert.True(result);
        Assert.True(_service.IsEnabled());
        Assert.Equal(TestCommand, _store.Values[AutoStartService.ValueName]);
    }

    [Fact]
    public void SetEnabled_False_RemovesOurValueButKeepsOtherRunEntries()
    {
        _service.SetEnabled(true);
        _store.Values["SomeOtherApp"] = "\"C:\\Other\\app.exe\"";

        bool result = _service.SetEnabled(false);

        Assert.False(result);
        Assert.False(_service.IsEnabled());
        Assert.False(_store.Values.ContainsKey(AutoStartService.ValueName));
        Assert.Equal("\"C:\\Other\\app.exe\"", _store.Values["SomeOtherApp"]);
    }

    [Fact]
    public void SetEnabled_FalseWhenAlreadyOff_IsHarmless()
    {
        Assert.False(_service.SetEnabled(false));
        Assert.False(_service.IsEnabled());
    }

    [Fact]
    public void Toggle_FlipsTheStateBothWays()
    {
        Assert.True(_service.Toggle());
        Assert.True(_service.IsEnabled());
        Assert.False(_service.Toggle());
        Assert.False(_service.IsEnabled());
    }

    [Fact]
    public void SetEnabled_TrueTwice_IsIdempotent()
    {
        Assert.True(_service.SetEnabled(true));
        Assert.True(_service.SetEnabled(true));
        Assert.True(_service.IsEnabled());
    }

    [Fact]
    public void IsEnabled_WhenStoreThrows_IsFalse()
    {
        var broken = new AutoStartService("k", TestCommand, new ThrowingStore());
        Assert.False(broken.IsEnabled());
    }

    [Fact]
    public void ValueName_IsTheDocumentedRunValue()
    {
        Assert.Equal("ExplorerABC", AutoStartService.ValueName);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", AutoStartService.RunKeyPath);
    }

    private sealed class FakeAutoStartStore : IAutoStartStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Read(string keyPath, string valueName) =>
            Values.TryGetValue(valueName, out string? value) ? value : null;

        public void Write(string keyPath, string valueName, string value) => Values[valueName] = value;

        public void Delete(string keyPath, string valueName) => Values.Remove(valueName);
    }

    private sealed class ThrowingStore : IAutoStartStore
    {
        public string? Read(string keyPath, string valueName) => throw new UnauthorizedAccessException("denied");
        public void Write(string keyPath, string valueName, string value) => throw new UnauthorizedAccessException("denied");
        public void Delete(string keyPath, string valueName) => throw new UnauthorizedAccessException("denied");
    }
}
