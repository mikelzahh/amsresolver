using System.Net;
using AMSResolver.Service;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class AccessGuardTests
{
    private static DefaultHttpContext MakeContext(
        IPAddress remoteIp,
        string host = "127.0.0.1",
        string? apiKey = null,
        bool withEditHeader = false)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remoteIp;
        context.Request.Host = new HostString(host);
        if (apiKey is not null)
            context.Request.Headers[AccessGuard.KeyHeader] = apiKey;
        if (withEditHeader)
            context.Request.Headers[AccessGuard.EditHeader] = "1";
        return context;
    }

    [Fact]
    public void LocalRequest_WithoutKey_IsAdmin_WhenAllowed()
    {
        var guard = new AccessGuard(new AccessControlOptions { AllowLocalWithoutKey = true }, editProfilesEnabled: true);
        var ctx = MakeContext(IPAddress.Loopback, withEditHeader: true);

        Assert.Equal(AccessRole.Admin, guard.ResolveRole(ctx));
        Assert.True(guard.CanAddNotes(ctx));
        Assert.True(guard.CanManageMaintenance(ctx));
        Assert.True(guard.CanEditProfiles(ctx));
    }

    [Fact]
    public void RemoteRequest_WithoutKey_IsViewer_AndCannotWrite()
    {
        var guard = new AccessGuard(new AccessControlOptions { AllowLocalWithoutKey = true }, editProfilesEnabled: true);
        var ctx = MakeContext(IPAddress.Parse("10.0.0.5"), host: "monitor.corp", withEditHeader: true);

        Assert.Equal(AccessRole.Viewer, guard.ResolveRole(ctx));
        Assert.False(guard.CanAddNotes(ctx));
        Assert.False(guard.CanManageMaintenance(ctx));
        Assert.False(guard.CanEditProfiles(ctx));
    }

    [Fact]
    public void RemoteRequest_WithOperatorKey_CanAddNotesOnly()
    {
        var guard = new AccessGuard(new AccessControlOptions
        {
            AllowLocalWithoutKey = false,
            OperatorApiKey = "op-secret-1",
            AdminApiKey = "admin-secret-2",
        }, editProfilesEnabled: true);
        var ctx = MakeContext(IPAddress.Parse("10.0.0.5"), host: "monitor.corp", apiKey: "op-secret-1", withEditHeader: true);

        Assert.Equal(AccessRole.Operator, guard.ResolveRole(ctx));
        Assert.True(guard.CanAddNotes(ctx));
        Assert.False(guard.CanManageMaintenance(ctx));
        Assert.False(guard.CanEditProfiles(ctx));
    }

    [Fact]
    public void RemoteRequest_WithAdminKey_HasFullAccess_WhenEditHeaderPresent()
    {
        var guard = new AccessGuard(new AccessControlOptions
        {
            AllowLocalWithoutKey = false,
            OperatorApiKey = "op-secret-1",
            AdminApiKey = "admin-secret-2",
        }, editProfilesEnabled: true);

        var withoutHeader = MakeContext(IPAddress.Parse("10.0.0.5"), host: "monitor.corp", apiKey: "admin-secret-2", withEditHeader: false);
        Assert.Equal(AccessRole.Admin, guard.ResolveRole(withoutHeader));
        Assert.False(guard.CanAddNotes(withoutHeader));
        Assert.False(guard.CanManageMaintenance(withoutHeader));
        Assert.False(guard.CanEditProfiles(withoutHeader));

        var withHeader = MakeContext(IPAddress.Parse("10.0.0.5"), host: "monitor.corp", apiKey: "admin-secret-2", withEditHeader: true);
        Assert.True(guard.CanAddNotes(withHeader));
        Assert.True(guard.CanManageMaintenance(withHeader));
        Assert.True(guard.CanEditProfiles(withHeader));
    }

    [Fact]
    public void InvalidKey_DowngradesEvenLocalRequestToViewer()
    {
        var guard = new AccessGuard(new AccessControlOptions
        {
            AllowLocalWithoutKey = true,
            AdminApiKey = "admin-secret-2",
        }, editProfilesEnabled: true);
        var ctx = MakeContext(IPAddress.Loopback, apiKey: "wrong-key", withEditHeader: true);

        Assert.Equal(AccessRole.Viewer, guard.ResolveRole(ctx));
        Assert.False(guard.CanAddNotes(ctx));
    }
}
