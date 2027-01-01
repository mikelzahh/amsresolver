using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class ChannelHealthTests
{
    [Fact]
    public void Evaluate_ReturnsWarn_OnConfigurationConflict()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: true,
            unresolvedPackageErrors: 5, intakeErrors: 2, packages: 100, pendingPackages: 0);

        Assert.Equal(ChannelHealth.Warn, status);
        Assert.Equal("Конфликт настроек", label);
    }

    [Fact]
    public void Evaluate_ReturnsDisabled_WhenChannelIsDisabled()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: true, configurationConflict: false,
            unresolvedPackageErrors: 3, intakeErrors: 1, packages: 100, pendingPackages: 5);

        Assert.Equal(ChannelHealth.Disabled, status);
        Assert.Equal("Не контролируется", label);
    }

    [Fact]
    public void Evaluate_ReturnsError_ForUnresolvedPackageErrors()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: false,
            unresolvedPackageErrors: 4, intakeErrors: 0, packages: 100, pendingPackages: 0);

        Assert.Equal(ChannelHealth.Error, status);
        Assert.Equal("Ошибка обработки", label);
    }

    [Fact]
    public void Evaluate_ReturnsError_ForIntakeErrorsOnly()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: false,
            unresolvedPackageErrors: 0, intakeErrors: 2, packages: 100, pendingPackages: 0);

        Assert.Equal(ChannelHealth.Error, status);
        Assert.Equal("Ошибка приёма", label);
    }

    [Fact]
    public void Evaluate_ReturnsWarn_WhenQueuePending()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: false,
            unresolvedPackageErrors: 0, intakeErrors: 0, packages: 50, pendingPackages: 3);

        Assert.Equal(ChannelHealth.Warn, status);
        Assert.Equal("Есть очередь", label);
    }

    [Fact]
    public void Evaluate_ReturnsOk_WhenHealthyAndHasPackages()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: false,
            unresolvedPackageErrors: 0, intakeErrors: 0, packages: 50, pendingPackages: 0);

        Assert.Equal(ChannelHealth.Ok, status);
        Assert.Equal("В норме", label);
    }

    [Fact]
    public void Evaluate_ReturnsUnknown_WhenNoPackagesYet()
    {
        var (status, label) = ChannelHealth.Evaluate(
            inCatalog: true, hasFilter: true, isDisabled: false, configurationConflict: false,
            unresolvedPackageErrors: 0, intakeErrors: 0, packages: 0, pendingPackages: 0);

        Assert.Equal(ChannelHealth.Unknown, status);
        Assert.Equal("Нет пакетов", label);
    }
}
