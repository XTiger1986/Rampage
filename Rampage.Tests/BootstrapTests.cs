using Xunit;

namespace Rampage.Tests;

public sealed class BootstrapTests
{
    // Stop after the real booter's assembly scan, before it can initialize a database.
    public sealed class ProbeApplication : SuperRampageApplication
    {
        public override void InitializeLogger(string[] args) =>
            throw new LoggerReached(EnvironmentName, args);

        public override void Run(string[] args) => throw new InvalidOperationException();
    }

    private sealed class LoggerReached(string? environment, string[] args) : Exception
    {
        public string? Environment { get; } = environment;
        public string[] Arguments { get; } = args;
    }

    [Fact]
    public void ExplicitEnvironmentReachesLoggerWithoutChangingRawArgs()
    {
        string[] args = ["--once"];
        var probe = Assert.Throws<LoggerReached>(() =>
            RampageBooter.Run<ProbeApplication>(new RampageOptions(args, "Staging")));
        Assert.Equal("Staging", probe.Environment);
        Assert.Same(args, probe.Arguments);
    }

    [Fact]
    public void WithoutExplicitEnvironmentTheFirstArgumentWinsThenDotnetThenDevelopment()
    {
        var previous = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Production");
            Assert.Equal("Staging", new ProbeApplication().InitializeEnvironment(["Staging"]));
            Assert.Equal("Production", new ProbeApplication().InitializeEnvironment([]));
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", null);
            Assert.Equal("Development", new ProbeApplication().InitializeEnvironment([]));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", previous);
        }
    }
}
