using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;
using Xunit;

namespace WalletFlow.BrowserTests;

[CollectionDefinition("WalletFlow browser tests", DisableParallelization = true)]
public sealed class WalletFlowBrowserCollection : ICollectionFixture<WalletFlowBrowserFixture>
{
    public const string Name = "WalletFlow browser tests";
}

public sealed class WalletFlowBrowserFixture : IAsyncLifetime
{
    private const string SharedApiKey = "browser-test-api-key";
    private const string SharedJwtSigningKey = "browser-test-jwt-signing-key-with-at-least-32-bytes";
    private readonly ConcurrentQueue<string> _serverOutput = new();
    private Process? _apiServer;
    private Process? _blazorServer;
    private IPlaywright? _playwright;
    private string? _temporaryDirectory;

    public IBrowser Browser { get; private set; } = null!;
    public string BaseAddress { get; private set; } = string.Empty;
    public string ApiAddress { get; private set; } = string.Empty;
    public string ServerOutput => GetServerOutput();

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        var configuredChannel = Environment.GetEnvironmentVariable("PLAYWRIGHT_CHANNEL");
        var launchOptions = new BrowserTypeLaunchOptions { Headless = true };
        if (!string.IsNullOrWhiteSpace(configuredChannel))
            launchOptions.Channel = configuredChannel;
        else if (OperatingSystem.IsWindows())
            launchOptions.Channel = "chrome";

        Browser = await _playwright.Chromium.LaunchAsync(launchOptions);

        var repositoryRoot = FindRepositoryRoot();
        var apiProjectDirectory = Path.Combine(repositoryRoot, "WalletFlow");
        var blazorProjectDirectory = Path.Combine(repositoryRoot, "WalletFlow.Blazor", "WalletFlow.Blazor");
        var apiAssembly = ResolveBuiltAssembly(apiProjectDirectory, "WalletFlow.dll");
        var blazorAssembly = ResolveBuiltAssembly(blazorProjectDirectory, "WalletFlow.Blazor.dll");

        var apiPort = GetAvailablePort();
        var blazorPort = GetAvailablePort();
        ApiAddress = $"http://127.0.0.1:{apiPort}/";
        BaseAddress = $"http://127.0.0.1:{blazorPort}/";

        _temporaryDirectory = Path.Combine(Path.GetTempPath(), $"WalletFlow.BrowserTests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(_temporaryDirectory);
        var dbPath = Path.Combine(_temporaryDirectory, "WalletFlow.BrowserTests.db");
        var dpKeysDir = Path.Combine(_temporaryDirectory, "dpkeys");
        Directory.CreateDirectory(dpKeysDir);

        _apiServer = StartDotnetProcess(
            apiProjectDirectory,
            apiAssembly,
            ApiAddress.TrimEnd('/'),
            new Dictionary<string, string>
            {
                ["ConnectionStrings__DefaultConnection"] = $"Data Source={dbPath}",
                ["Database__AutoMigrate"] = "true",
                ["DataProtection__KeysDirectory"] = dpKeysDir,
                ["Authentication__ApiKey"] = SharedApiKey,
                ["Authentication__Jwt__SigningKey"] = SharedJwtSigningKey,
                ["Authentication__Jwt__Issuer"] = "WalletFlow",
                ["Authentication__Jwt__Audience"] = "WalletFlow.Api",
                ["Email__Smtp__Host"] = ""
            });
        await WaitForServerAsync(_apiServer, $"{ApiAddress}health", "API");

        _blazorServer = StartDotnetProcess(
            blazorProjectDirectory,
            blazorAssembly,
            BaseAddress.TrimEnd('/'),
            new Dictionary<string, string>
            {
                ["ConnectionStrings__DefaultConnection"] = $"Data Source={dbPath}",
                ["Database__AutoMigrate"] = "false",
                ["DataProtection__KeysDirectory"] = dpKeysDir,
                ["Api__BaseUrl"] = ApiAddress,
                ["Authentication__ApiKey"] = SharedApiKey,
                ["Authentication__Jwt__SigningKey"] = SharedJwtSigningKey,
                ["Authentication__Jwt__Issuer"] = "WalletFlow",
                ["Authentication__Jwt__Audience"] = "WalletFlow.Api",
                ["Identity__RequireConfirmedEmail"] = "false",
                ["Email__Smtp__Host"] = ""
            });
        await WaitForServerAsync(_blazorServer, BaseAddress, "Blazor");
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
            await Browser.DisposeAsync();
        _playwright?.Dispose();

        await StopProcessAsync(_blazorServer);
        await StopProcessAsync(_apiServer);

        if (_temporaryDirectory is not null &&
            Path.GetFullPath(_temporaryDirectory).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(_temporaryDirectory))
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.Delete(_temporaryDirectory, recursive: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 9)
                        break;
                    await Task.Delay(150);
                }
            }
        }
    }

    private Process StartDotnetProcess(
        string workingDirectory,
        string assemblyPath,
        string url,
        IReadOnlyDictionary<string, string> environment)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(assemblyPath);
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add(url);
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Development";
        startInfo.Environment["ASPNETCORE_URLS"] = url;
        foreach (var pair in environment)
            startInfo.Environment[pair.Key] = pair.Value;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, eventArgs) => AddOutput(eventArgs.Data);
        process.ErrorDataReceived += (_, eventArgs) => AddOutput(eventArgs.Data);
        if (!process.Start())
            throw new InvalidOperationException($"Não foi possível iniciar o processo {Path.GetFileName(assemblyPath)}.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task StopProcessAsync(Process? process)
    {
        if (process is null) return;
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        process.Dispose();
    }

    private static string ResolveBuiltAssembly(string projectDirectory, string dllName)
    {
        var releaseAssembly = Path.Combine(projectDirectory, "bin", "Release", "net10.0", dllName);
        var debugAssembly = Path.Combine(projectDirectory, "bin", "Debug", "net10.0", dllName);
        var selected = File.Exists(debugAssembly) && (!File.Exists(releaseAssembly) || File.GetLastWriteTimeUtc(debugAssembly) >= File.GetLastWriteTimeUtc(releaseAssembly))
            ? debugAssembly
            : releaseAssembly;
        if (!File.Exists(selected))
            throw new FileNotFoundException($"O assembly {dllName} não foi compilado para os testes de navegador.", selected);
        return selected;
    }

    private async Task WaitForServerAsync(Process process, string healthUrl, string label)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var timeoutAt = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < timeoutAt)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"O servidor {label} encerrou durante a inicialização.{Environment.NewLine}{GetServerOutput()}");
            }

            try
            {
                using var response = await client.GetAsync(healthUrl);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // Kestrel ainda está iniciando.
            }
            catch (TaskCanceledException)
            {
                // A primeira resposta pode exceder o limite enquanto o banco é migrado.
            }

            await Task.Delay(250);
        }

        throw new TimeoutException(
            $"O servidor {label} não respondeu em 45 segundos.{Environment.NewLine}{GetServerOutput()}");
    }

    private void AddOutput(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
            _serverOutput.Enqueue(line);
    }

    private string GetServerOutput() => string.Join(Environment.NewLine, _serverOutput.TakeLast(40));

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WalletFlow.WebApi.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Não foi possível localizar WalletFlow.WebApi.slnx.");
    }
}
