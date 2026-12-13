using FileTransferApp.Core.Services.Impl;
using FileTransferApp.Views;
using Xunit;

namespace FileTransferApp.Tests;

/// <summary>
/// 关闭行为与启动设置的持久化解析逻辑（纯逻辑，无 UI 依赖）。
/// </summary>
public class CloseBehaviorStore_Tests
{
    private static InMemorySettingsStore NewStore() => new();

    [Fact]
    public void ReadPersistedBehavior_NullStore_ReturnsAsk()
    {
        Assert.Equal(CloseBehavior.Ask, CloseBehaviorStore.ReadPersistedBehavior(null));
    }

    [Fact]
    public void ReadPersistedBehavior_MissingKey_ReturnsAsk()
    {
        Assert.Equal(CloseBehavior.Ask, CloseBehaviorStore.ReadPersistedBehavior(NewStore()));
    }

    [Fact]
    public void ReadPersistedBehavior_UnknownValue_ReturnsAsk()
    {
        var store = NewStore();
        store.WriteRaw(CloseBehaviorStore.Key, "\"weird\"");
        Assert.Equal(CloseBehavior.Ask, CloseBehaviorStore.ReadPersistedBehavior(store));
    }

    [Theory]
    [InlineData("tray", CloseBehavior.Tray)]
    [InlineData("quit", CloseBehavior.Quit)]
    [InlineData("ask", CloseBehavior.Ask)]
    public void ReadPersistedBehavior_KnownValues(string raw, CloseBehavior expected)
    {
        var store = NewStore();
        store.WriteRaw(CloseBehaviorStore.Key, raw);
        Assert.Equal(expected, CloseBehaviorStore.ReadPersistedBehavior(store));
    }

    [Fact]
    public void WriteBehavior_RoundTrips()
    {
        var store = NewStore();
        CloseBehaviorStore.WriteBehavior(store, CloseBehavior.Quit);
        Assert.Equal(CloseBehavior.Quit, CloseBehaviorStore.ReadPersistedBehavior(store));

        CloseBehaviorStore.WriteBehavior(store, CloseBehavior.Tray);
        Assert.Equal(CloseBehavior.Tray, CloseBehaviorStore.ReadPersistedBehavior(store));

        CloseBehaviorStore.WriteBehavior(store, CloseBehavior.Ask);
        Assert.Equal(CloseBehavior.Ask, CloseBehaviorStore.ReadPersistedBehavior(store));
    }

    [Fact]
    public void WriteBehavior_NullStore_DoesNotThrow()
    {
        CloseBehaviorStore.WriteBehavior(null, CloseBehavior.Tray);
    }
}

public class StartupSettings_Tests
{
    private static InMemorySettingsStore NewStore() => new();

    [Fact]
    public void ReadAutoStartSilent_NullStore_ReturnsFalse()
    {
        Assert.False(StartupSettings.ReadAutoStartSilent(null));
    }

    [Fact]
    public void ReadAutoStartSilent_MissingKey_ReturnsFalse()
    {
        Assert.False(StartupSettings.ReadAutoStartSilent(NewStore()));
    }

    [Fact]
    public void ReadAutoStartSilent_InvalidValue_ReturnsFalse()
    {
        var store = NewStore();
        store.WriteRaw(StartupSettings.AutoStartSilentKey, "not-a-bool");
        Assert.False(StartupSettings.ReadAutoStartSilent(store));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("TRUE", true)]
    public void ReadAutoStartSilent_KnownValues(string raw, bool expected)
    {
        var store = NewStore();
        store.WriteRaw(StartupSettings.AutoStartSilentKey, raw);
        Assert.Equal(expected, StartupSettings.ReadAutoStartSilent(store));
    }

    [Fact]
    public void WriteAutoStartSilent_RoundTrips()
    {
        var store = NewStore();
        StartupSettings.WriteAutoStartSilent(store, true);
        Assert.True(StartupSettings.ReadAutoStartSilent(store));

        StartupSettings.WriteAutoStartSilent(store, false);
        Assert.False(StartupSettings.ReadAutoStartSilent(store));
    }
}
