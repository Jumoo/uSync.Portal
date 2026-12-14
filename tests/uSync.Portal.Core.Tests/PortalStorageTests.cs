using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using uSync.Portal.Hosting;

namespace uSync.Portal.Core.Tests;

public sealed class PortalStorageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("portal-storage-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name, params (string File, string Json)[] files)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        foreach (var (file, json) in files)
            File.WriteAllText(Path.Combine(folder, file), json);
        return folder;
    }

    private WebApplicationBuilder Builder(params string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = Folder("app", ("sites.json", """{ "Sites": [ { "Id": "from-app" } ] }""")),
            EnvironmentName = "Production",
        });
        PortalStorage.AddConfigFiles(builder.Configuration, builder.Configuration, builder.Environment.ContentRootPath);
        return builder;
    }

    [Fact]
    public void Without_a_config_folder_sites_json_comes_from_the_app()
    {
        var builder = Builder();

        Assert.Equal("from-app", builder.Configuration["Sites:0:Id"]);
    }

    [Fact]
    public void A_config_folder_supplies_sites_json_and_appsettings()
    {
        var config = Folder("config",
            ("sites.json", """{ "Sites": [ { "Id": "from-config" } ] }"""),
            ("appsettings.json", """{ "Portal": { "Brand": { "Name": "Acme" } } }"""));

        var builder = Builder($"--{PortalStorage.ConfigPathKey}={config}");

        Assert.Equal("from-config", builder.Configuration["Sites:0:Id"]);
        Assert.Equal("Acme", builder.Configuration["Portal:Brand:Name"]);
    }

    [Fact]
    public void Environment_variables_and_the_command_line_win_over_the_config_folders_appsettings()
    {
        var config = Folder("config",
            ("sites.json", """{ "Sites": [] }"""),
            ("appsettings.json", """{ "StorageTest": { "FromEnv": "file", "FromArgs": "file", "FileOnly": "file" } }"""));
        Environment.SetEnvironmentVariable("StorageTest__FromEnv", "env");
        try
        {
            var builder = Builder($"--{PortalStorage.ConfigPathKey}={config}", "--StorageTest:FromArgs=args");

            Assert.Equal("env", builder.Configuration["StorageTest:FromEnv"]);
            Assert.Equal("args", builder.Configuration["StorageTest:FromArgs"]);
            Assert.Equal("file", builder.Configuration["StorageTest:FileOnly"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("StorageTest__FromEnv", null);
        }
    }

    [Fact]
    public void Appsettings_in_the_config_folder_is_optional()
    {
        var config = Folder("config", ("sites.json", """{ "Sites": [ { "Id": "only-sites" } ] }"""));

        var builder = Builder($"--{PortalStorage.ConfigPathKey}={config}");

        Assert.Equal("only-sites", builder.Configuration["Sites:0:Id"]);
    }

    [Fact]
    public void A_missing_config_folder_says_which_folder()
    {
        var missing = Path.Combine(_root, "nowhere");

        var error = Assert.Throws<InvalidOperationException>(() => Builder($"--{PortalStorage.ConfigPathKey}={missing}"));

        Assert.Contains(missing, error.Message);
    }

    [Fact]
    public void A_keys_folder_keeps_the_sign_in_keys_there()
    {
        var keys = Path.Combine(_root, "keys");
        var builder = Builder($"--{PortalStorage.KeysPathKey}={keys}");
        PortalStorage.AddKeys(builder.Services, builder.Configuration, builder.Environment.ContentRootPath);

        using var services = builder.Services.BuildServiceProvider();
        var repository = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;

        var folder = Assert.IsType<Microsoft.AspNetCore.DataProtection.Repositories.FileSystemXmlRepository>(repository).Directory;
        Assert.Equal(keys, folder.FullName);
    }

    [Theory]
    [InlineData(PortalStorage.ConfigPathKey, "wwwroot")]
    [InlineData(PortalStorage.KeysPathKey, "wwwroot/keys")]
    [InlineData(PortalStorage.ConfigPathKey, "./wwwroot/config/")]
    [InlineData(uSync.Portal.Activity.PortalDataFolder.DataPathKey, "wwwroot/data")]
    public void A_folder_inside_the_web_root_stops_the_portal_starting(string key, string value)
    {
        var app = Folder("served");
        var config = new ConfigurationBuilder().AddInMemoryCollection([new(key, value)]).Build();

        var error = Assert.Throws<InvalidOperationException>(() => PortalStorage.CheckNotServed(config, app, Path.Combine(app, "wwwroot")));
        Assert.Contains(key, error.Message);
    }

    [Theory]
    [InlineData("config")]
    [InlineData("App_Data")]
    [InlineData("wwwroot-keys")]
    [InlineData("../elsewhere")]
    public void Folders_outside_the_web_root_are_fine(string value)
    {
        var app = Folder("outside");
        var config = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new(PortalStorage.ConfigPathKey, value),
            new(PortalStorage.KeysPathKey, value),
            new(uSync.Portal.Activity.PortalDataFolder.DataPathKey, value),
        ]).Build();

        PortalStorage.CheckNotServed(config, app, Path.Combine(app, "wwwroot"));
    }
}
