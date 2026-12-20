using Balda.Application;
using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Infrastructure;
using Balda.Server.Auth;
using NetArchTest.Rules;
using Xunit;

namespace Balda.Architecture.Tests;

/// <summary>
/// Fitness functions enforcing ADR-0001 Clean Architecture Dependency Rule
/// (FOSA 2e ch06 p.87-88, Clean Code 2e ch20 &amp; ch27).
/// </summary>
public sealed class DependencyRuleTests
{
    [Fact]
    public void Domain_Should_Not_Depend_On_Outer_Layers_Or_Azure()
    {
        var result = Types.InAssembly(typeof(Game).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Balda.Application",
                "Balda.Contracts",
                "Balda.Infrastructure",
                "Balda.Server",
                "Balda.Client",
                "Azure",
                "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Application_Should_Not_Depend_On_Infrastructure_Server_Client_Or_Azure()
    {
        var result = Types.InAssembly(typeof(AppError).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Balda.Infrastructure",
                "Balda.Server",
                "Balda.Client",
                "Balda.Contracts",
                "Azure",
                "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Contracts_Should_Remain_Thin_Wire_Dtos()
    {
        var result = Types.InAssembly(typeof(GameSnapshotDto).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Balda.Domain",
                "Balda.Application",
                "Balda.Infrastructure",
                "Balda.Server",
                "Azure")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Infrastructure_Should_Not_Depend_On_Server_Or_Client()
    {
        var result = Types.InAssembly(typeof(InfrastructureServiceCollectionExtensions).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("Balda.Server", "Balda.Client")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(result));
    }

    [Fact]
    public void Server_Type_Exists_For_Composition_Root_Check()
    {
        Assert.Equal("AllowedPlayersOnly", BaldaAuthConstants.AllowedPlayersPolicy);
    }

    private static string FormatFailures(TestResult result) =>
        result.FailingTypeNames is { Count: > 0 }
            ? $"Violations: {string.Join(", ", result.FailingTypeNames)}"
            : "Architecture rule violated.";
}
