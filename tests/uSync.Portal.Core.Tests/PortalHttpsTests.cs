using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

using uSync.Portal.Hosting;

namespace uSync.Portal.Core.Tests;

public class PortalHttpsTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(string? useHttps)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(useHttps is null ? [] : [new(PortalHttps.SettingKey, useHttps)])
            .Build();

    [Theory]
    [InlineData("Production", null, true)]
    [InlineData("Staging", null, true)]
    [InlineData("Development", null, false)]
    [InlineData("Development", "true", true)]
    [InlineData("Production", "false", false)]
    public void Required_by_default_outside_development(string environment, string? setting, bool expected)
        => Assert.Equal(expected, PortalHttps.IsRequired(Config(setting), new Env(environment)));
}
