using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using log4net.Appender;
using log4net.Config;
using log4net.Repository;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Rampage.AppLog;
using Rampage.Web.Mvc;
using Xunit;
using LoggerFactory = Rampage.AppLog.LoggerFactory;

namespace Rampage.Tests;

/// <summary>使用真实日志仓库和临时文件，测试程序集内串行运行。</summary>
public sealed class LoggingTests : IDisposable
{
    private const string Fields = "%SystemLog{Id}|%SystemLog{LogTime}|%SystemLog{Level}|%SystemLog{Source}|%SystemLog{Class}|%SystemLog{Method}|%SystemLog{Message}%newline";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rampage-logging-");
    private readonly ILoggerRepository _repository = RampageLogger.InnerLogger.InnerLogger.Logger.Repository
        ?? throw new InvalidOperationException("The framework logger has no repository.");
    private readonly Action<SystemLog>? _previousHandler = LoggerFactory.SetLogClientDataHandler;
    private readonly bool _previousDebug = LoggerFactory.CaptureStackTraceForDebug;
    private string Output => Path.Combine(_folder.FullName, "events.log");
    private string ConfigPath => Path.Combine(_folder.FullName, "log4net.config");

    public LoggingTests()
    {
        _repository.ResetConfiguration();
        LoggerFactory.SetLogClientDataHandler = null;
        LoggerFactory.CaptureStackTraceForDebug = false;
    }

    public void Dispose()
    {
        try
        {
            _repository.Shutdown();
            _repository.ResetConfiguration();
        }
        finally
        {
            LoggerFactory.SetLogClientDataHandler = _previousHandler;
            LoggerFactory.CaptureStackTraceForDebug = _previousDebug;
            _folder.Delete(recursive: true);
        }
    }

    private void WriteConfig(string level, string pattern = Fields)
    {
        // 与工具宿主相同的 configuration 外层、命名日志器和未限定程序集的布局名称。
        var config = XElement.Parse("""
            <configuration>
              <log4net update="Overwrite">
                <logger name="RampageLogger">
                  <level />
                  <appender-ref ref="file" />
                </logger>
                <appender name="file" type="log4net.Appender.FileAppender">
                  <param name="Encoding" value="utf-8" />
                  <file />
                  <appendToFile value="true" />
                  <lockingModel type="log4net.Appender.FileAppender+MinimalLock" />
                  <layout type="Rampage.AppLog.LogPatternLayout"><conversionPattern /></layout>
                </appender>
              </log4net>
            </configuration>
            """);
        config.Descendants("level").Single().SetAttributeValue("value", level);
        config.Descendants("file").Single().SetAttributeValue("value", Output);
        config.Descendants("conversionPattern").Single().SetAttributeValue("value", pattern);
        config.Save(ConfigPath);
    }

    [Fact]
    public void FacadeRendersSevenSystemLogFieldsAndExceptionAsUtf8()
    {
        WriteConfig("ALL");
        XmlConfigurator.Configure(_repository, new FileInfo(ConfigPath));
        Assert.Same(LoggerFactory.GetLogger(), RampageLogger.InnerLogger);
        Assert.Same(RampageLogger.InnerLogger, LoggerFactory.GetLogger("RampageLogger"));
        LoggerFactory.SetLogClientDataHandler = record => record.ClientInfo = "test-client";
        var info = RampageLogger.Info("中文 — English — 日本語 — 🌐");
        Assert.Equal("test-client", info.ClientInfo);
        Assert.True(Guid.TryParseExact(info.Id, "N", out _));
        Assert.Equal("INFO", info.Level);
        var exception = Assert.Throws<InvalidOperationException>(() => FailForLog());
        var error = RampageLogger.Error("写入失败", exception);
        Assert.Equal("ERROR", error.Level);
        Assert.False(string.IsNullOrEmpty(error.Source));
        Assert.False(string.IsNullOrEmpty(error.Class));
        Assert.False(string.IsNullOrEmpty(error.Method));
        Assert.Contains(nameof(FailForLog), error.StackTrace);
        Assert.Equal("写入失败" + Environment.NewLine + "synthetic exception", error.Message);
        var text = File.ReadAllText(Output, StrictUtf8);
        foreach (var entry in new[] { info, error })
        {
            Assert.Contains($"{entry.Id}|{entry.LogTime}|{entry.Level}|{entry.Source}|{entry.Class}|{entry.Method}|{entry.Message}", text);
        }
    }

    private static void FailForLog() => throw new InvalidOperationException("synthetic exception");

    private sealed class ErrorHandler(IWebHostEnvironment host)
        : CommonMiddleware(_ => Task.CompletedTask, host)
    {
        public Task Handle(HttpContext context, Exception error) => HandleExceptionAsync(context, error);
    }

    [Fact]
    public async Task PublicErrorIdMatchesLogEntryWithoutExposingPrivateFields()
    {
        WriteConfig("WARN");
        XmlConfigurator.Configure(_repository, new FileInfo(ConfigPath));
        var app = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ContentRootPath = _folder.FullName
        });
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        using var response = new MemoryStream();
        context.Response.Body = response;
        LoggerFactory.SetLogClientDataHandler = record => record.CookieData = "synthetic-cookie";
        await new ErrorHandler(app.Environment).Handle(context, new InvalidOperationException("private-message"));
        var client = StrictUtf8.GetString(response.ToArray());
        var log = File.ReadAllText(Output, StrictUtf8);
        var id = log.Split('|')[0];
        Assert.Equal(500, context.Response.StatusCode);
        Assert.True(Guid.TryParseExact(id, "N", out _));
        Assert.Contains(id, client);
        Assert.DoesNotContain("private-message", client);
        Assert.Contains("private-message", log);
        Assert.DoesNotContain("synthetic-cookie", log);
    }

    [Fact]
    public void ApplicationUsesNamedConfigurationFromItsBaseDirectory()
    {
        var configDirectory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "config"));
        var environment = "LoggingTest" + Guid.NewGuid().ToString("N");
        string path = Path.Combine(configDirectory.FullName, $"log4net.{environment}.config");
        WriteConfig("WARN");
        File.Copy(ConfigPath, path);
        try
        {
            var app = new RampageBasicApplication { EnvironmentName = environment };
            app.InitializeLogger([]);
            RampageLogger.Info("filtered");
            RampageLogger.Warn("named-configuration");
            string log = File.ReadAllText(Output, StrictUtf8);
            Assert.Contains("named-configuration", log);
            Assert.DoesNotContain("filtered", log);
        }
        finally
        {
            _repository.Shutdown();
            File.Delete(path);
        }
    }

    [Fact]
    public void ThresholdFiltersDebugAndInfoButPreservesWarningErrorAndFatal()
    {
        WriteConfig("WARN", "%SystemLog{Level}|%SystemLog{Message}%newline");
        XmlConfigurator.Configure(_repository, new FileInfo(ConfigPath));
        Assert.False(RampageLogger.InnerLogger.InnerLogger.IsDebugEnabled);
        LoggerFactory.CaptureStackTraceForDebug = true;
        Assert.True(string.IsNullOrEmpty(RampageLogger.Debug("filtered-debug").StackTrace));
        RampageLogger.Info("filtered-info");
        RampageLogger.Warn("warning");
        RampageLogger.Error(new InvalidOperationException("error"));
        RampageLogger.Fatal(new InvalidOperationException("fatal"));
        var text = File.ReadAllText(Output, StrictUtf8);
        Assert.DoesNotContain("filtered-", text);
        Assert.Contains("WARN|warning", text);
        Assert.Contains("ERROR|error", text);
        Assert.Contains("FATAL|fatal", text);
    }

    [Fact]
    public async Task MinimalLockReleasesTheFileBetweenWritesAndPreservesConcurrentMessages()
    {
        WriteConfig("ALL", "%SystemLog{Message}%newline");
        XmlConfigurator.Configure(_repository, new FileInfo(ConfigPath));
        var appender = Assert.IsType<FileAppender>(Assert.Single(_repository.GetAppenders()));
        Assert.IsType<FileAppender.MinimalLock>(appender.LockingModel);
        var messages = Enumerable.Range(0, 256).Select(i => $"并发-{i:D3}").ToArray();
        await Task.WhenAll(messages.Chunk(32).Select(batch => Task.Run(() =>
        {
            foreach (var message in batch) RampageLogger.Info(message);
        })));
        // 仓库仍处于工作状态时就应能独占打开，下一次写入仍应追加。
        using (var stream = File.Open(Output, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(stream.Length > 0);
        RampageLogger.Info("tail");
        var lines = File.ReadAllLines(Output, StrictUtf8);
        Assert.Equal("tail", lines[^1]);
        Assert.Equal(messages, lines[..^1].OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    private sealed class Clock : RollingFileAppender.IDateTime
    {
        public DateTime Now { get; set; } = new(2030, 4, 5, 9, 15, 0);
    }

    private Clock ConfigureRolling(long maxBytes)
    {
        var clock = new Clock();
        var layout = new LogPatternLayout { ConversionPattern = "%SystemLog{Message}%newline" };
        layout.ActivateOptions();
        var appender = new RollingFileAppender
        {
            Name = "rolling", File = Path.Combine(_folder.FullName, "events-"),
            Layout = layout, Encoding = StrictUtf8, AppendToFile = true,
            RollingStyle = RollingFileAppender.RollingMode.Composite,
            DateTimeStrategy = clock, DatePattern = "yyyyMMddHH\".log\"",
            StaticLogFileName = false, MaxFileSize = maxBytes, MaxSizeRollBackups = 10
        };
        appender.ActivateOptions();
        BasicConfigurator.Configure(_repository, appender);
        return clock;
    }

    [Fact]
    public void CompositeRollsAtTheHourBoundaryWithoutWaitingForWallTime()
    {
        var clock = ConfigureRolling(5 * 1024 * 1024);
        RampageLogger.Info("before");
        clock.Now = clock.Now.AddHours(1);
        RampageLogger.Info("after");
        _repository.Shutdown();
        Assert.Equal("before", File.ReadAllText(Path.Combine(_folder.FullName, "events-2030040509.log"), StrictUtf8).Trim());
        Assert.Equal("after", File.ReadAllText(Path.Combine(_folder.FullName, "events-2030040510.log"), StrictUtf8).Trim());
    }

    [Fact]
    public void CompositeRollsBySizeWithinTheSameHourWithoutLosingMessages()
    {
        ConfigureRolling(80);
        var messages = Enumerable.Range(1, 4).Select(i => $"{i}-{new string('x', 90)}").ToArray();
        foreach (var message in messages) RampageLogger.Info(message);
        _repository.Shutdown();
        var files = _folder.GetFiles("events-2030040509*");
        Assert.Equal(messages.Length, files.Length);
        var lines = files.SelectMany(file => File.ReadAllLines(file.FullName, StrictUtf8));
        Assert.Equal(messages, lines.OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrMalformedConfigurationReportsTheFileAndRecoversAfterRepair(bool malformed)
    {
        if (malformed)
            File.WriteAllText(ConfigPath, "<configuration><log4net><broken>DO_NOT_PRINT</log4net></configuration>");
        var previous = Console.Error;
        using var capture = new StringWriter();
        try
        {
            Console.SetError(capture);
            LoggerFactory.Configure(ConfigPath);
        }
        finally
        {
            Console.SetError(previous);
        }
        var diagnostic = capture.ToString();
        Assert.Contains("[Rampage] log4net", diagnostic);
        Assert.Contains(Path.GetFileName(ConfigPath), diagnostic);
        Assert.DoesNotContain("DO_NOT_PRINT", diagnostic);

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, EventArgs args)
        {
            if (_repository.GetAppenders().Any(appender => appender.Name == "file"))
                ready.TrySetResult();
        }
        _repository.ConfigurationChanged += Changed;
        try
        {
            WriteConfig("WARN", "%SystemLog{Message}%newline");
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            RampageLogger.Warn("recovered");
            Assert.Equal(new[] { "recovered" }, File.ReadAllLines(Output, StrictUtf8));
        }
        finally
        {
            _repository.ConfigurationChanged -= Changed;
        }
    }

    [Fact]
    public async Task ConfigureAndWatchReloadsTheLevelOnTheCachedLogger()
    {
        WriteConfig("DEBUG", "%SystemLog{Message}%newline");
        LoggerFactory.Configure(ConfigPath);
        var logger = LoggerFactory.GetLogger();
        Assert.True(logger.InnerLogger.IsDebugEnabled);
        logger.Debug("before");
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, EventArgs args)
        {
            if (!logger.InnerLogger.IsDebugEnabled && logger.InnerLogger.IsWarnEnabled)
                reloaded.TrySetResult();
        }
        _repository.ConfigurationChanged += Changed;
        try
        {
            WriteConfig("WARN", "%SystemLog{Message}%newline");
            await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            logger.Debug("filtered");
            logger.Warn("after");
            Assert.Equal(new[] { "before", "after" }, File.ReadAllLines(Output, StrictUtf8));
        }
        finally
        {
            _repository.ConfigurationChanged -= Changed;
        }
    }
}
