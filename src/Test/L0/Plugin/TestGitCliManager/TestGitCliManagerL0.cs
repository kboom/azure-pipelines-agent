using Agent.Plugins.Repository;
using Agent.Sdk;
using Microsoft.VisualStudio.Services.Agent.Tests;
using Microsoft.VisualStudio.Services.Agent.Util;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Test.L0.Plugin.TestGitCliManager
{
    public class TestGitCliManagerL0
    {
        private readonly string gitPath = Path.Combine("agenthomedirectory", "externals", "git", "cmd", "git.exe");
        private readonly string ffGitPath = Path.Combine("agenthomedirectory", "externals", "ff_git", "cmd", "git.exe");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        [Trait("Level", "L0")]
        [Trait("Category", "Plugin")]
        [Trait("SkipOn", "darwin")]
        [Trait("SkipOn", "linux")]
        public async Task ExecuteGitCommandAsync_RedactsSignedUrisFromStdoutAndStderr(
            bool useAdditionalCommandLineOverload)
        {
            const string stdout = "remote: downloading https://artifactsa.blob.core.windows.net/git/packs/pack-a.pack?sv=2025-05-05&se=2030-01-01T00%3A00%3A00Z&sp=r&SIG=FAKE-STDOUT-SIGNATURE%2B%2F%3D#pack";
            const string stderr = "fatal: unable to access 'https://artifactsb.blob.core.windows.net/git/bundles/bundle-list?sp=r&sv=2025-05-05&se=2030-01-01T00%3A00%3A00Z&sig=FAKE-STDERR-SIGNATURE%2B%2F%3D': The requested URL returned error: 403";
            const string ordinaryOutput = "Enumerating objects: 42, done.";
            const string ordinaryRepositoryOutput = "From https://dev.azure.com/fabrikam/project/_git/repository?version=GBmain";
            var trace = new RecordingTraceWriter();
            var context = new MockAgentTaskPluginExecutionContext(trace);
            var gitCliManager = CreateExecutingGitCliManager(
                $"{stdout}{Environment.NewLine}{ordinaryRepositoryOutput}",
                $"{stderr}{Environment.NewLine}{ordinaryOutput}");

            int exitCode = await gitCliManager.ExecuteWithLoggedOutputAsync(
                context,
                useAdditionalCommandLineOverload);

            Assert.Equal(0, exitCode);
            string loggedOutput = string.Join(Environment.NewLine, trace.Messages);
            Assert.Contains("remote: downloading ***", trace.Messages);
            Assert.Contains(
                "fatal: unable to access '***': The requested URL returned error: 403",
                trace.Messages);
            Assert.Contains(ordinaryOutput, trace.Messages);
            Assert.Contains(ordinaryRepositoryOutput, trace.Messages);
            Assert.DoesNotContain("artifactsa.blob.core.windows.net", loggedOutput);
            Assert.DoesNotContain("/git/packs/pack-a.pack", loggedOutput);
            Assert.DoesNotContain("FAKE-STDOUT-SIGNATURE", loggedOutput);
            Assert.DoesNotContain("artifactsb.blob.core.windows.net", loggedOutput);
            Assert.DoesNotContain("/git/bundles/bundle-list", loggedOutput);
            Assert.DoesNotContain("FAKE-STDERR-SIGNATURE", loggedOutput);
            Assert.DoesNotContain("sig=", loggedOutput);
            Assert.DoesNotContain("SIG=", loggedOutput);
            Assert.DoesNotContain("se=", loggedOutput);
            Assert.DoesNotContain("sp=", loggedOutput);
            Assert.DoesNotContain("sv=", loggedOutput);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Plugin")]
        [Trait("SkipOn", "darwin")]
        [Trait("SkipOn", "linux")]
        public async Task ExecuteGitCommandAsync_PreservesRawCapturedOutput()
        {
            const string stdout = "https://artifactsc.blob.core.windows.net/git/packs/pack-c.pack?sv=2025-05-05&se=2030-01-01T00%3A00%3A00Z&sp=r&sig=FAKE-CAPTURED-SIGNATURE%2B%2F%3D";
            const string stderr = "error: failed to download (https://artifactsd.blob.core.windows.net/git/packs/pack-d.pack?sv=2025-05-05&se=2030-01-01T00%3A00%3A00Z&sp=r&sig=FAKE-LOGGED-SIGNATURE%2B%2F%3D).";
            var trace = new RecordingTraceWriter();
            var context = new MockAgentTaskPluginExecutionContext(trace);
            var gitCliManager = CreateExecutingGitCliManager(stdout, stderr);
            var capturedOutput = new List<string>();

            int exitCode = await gitCliManager.ExecuteWithCapturedOutputAsync(context, capturedOutput);

            Assert.Equal(0, exitCode);
            Assert.Single(capturedOutput);
            Assert.Equal(stdout, capturedOutput[0]);
            string loggedOutput = string.Join(Environment.NewLine, trace.Messages);
            Assert.Contains("error: failed to download (***).", trace.Messages);
            Assert.DoesNotContain("artifactsd.blob.core.windows.net", loggedOutput);
            Assert.DoesNotContain("/git/packs/pack-d.pack", loggedOutput);
            Assert.DoesNotContain("FAKE-LOGGED-SIGNATURE", loggedOutput);
            Assert.DoesNotContain("sig=", loggedOutput);
            Assert.DoesNotContain("se=", loggedOutput);
            Assert.DoesNotContain("sp=", loggedOutput);
            Assert.DoesNotContain("sv=", loggedOutput);
        }

        private static ExecutingGitCliManager CreateExecutingGitCliManager(string stdout, string stderr)
        {
            string powershellPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            var environment = new Dictionary<string, string>
            {
                ["TEST_GIT_STDOUT"] = stdout,
                ["TEST_GIT_STDERR"] = stderr,
            };
            return new ExecutingGitCliManager(powershellPath, environment);
        }

        private Tuple<Mock<ArgUtilInstanced>, MockAgentTaskPluginExecutionContext> SetupMocksForGitLfsFetchTests(TestHostContext hostContext)
        {
            Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
            {
                CallBase = true
            };

            argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
            argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
            argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

            var context = new MockAgentTaskPluginExecutionContext(hostContext.GetTrace());
            context.Variables.Add("agent.homedirectory", "agenthomedirectory");
            context.Variables.Add("agent.workfolder", "agentworkfolder");

            return Tuple.Create(argUtilInstanced, context);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Plugin")]
        [Trait("SkipOn", "darwin")]
        [Trait("SkipOn", "linux")]
        public void TestGetInternalGitPaths()
        {
            using var hostContext = new TestHostContext(this);

            // Setup
            var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
            var mocks = SetupMocksForGitLfsFetchTests(hostContext);
            var argUtilInstanced = mocks.Item1;
            var mockAgentTaskPluginExecutionContext = mocks.Item2;

            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            MockGitCliManager gitCliManagerMock = new();
            var (resolvedGitPath, resolvedGitLfsPath) = gitCliManagerMock.GetInternalGitPaths(mockAgentTaskPluginExecutionContext);
            Assert.Equal(resolvedGitPath, gitPath);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Plugin")]
        public async Task TestGitLfsFetchLfsConfigDoesNotExist()
        {
            using var hostContext = new TestHostContext(this);
            // Setup
            var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
            var mocks = SetupMocksForGitLfsFetchTests(hostContext);
            var argUtilInstanced = mocks.Item1;
            var mockAgentTaskPluginExecutionContext = mocks.Item2;

            try
            {
                ArgUtil.ArgUtilInstance = argUtilInstanced.Object;

                var gitCliManagerMock = new MockGitCliManager()
                {
                    IsLfsConfigExistsing = false
                };

                await gitCliManagerMock.LoadGitExecutionInfo(mockAgentTaskPluginExecutionContext, true);

                ArgUtil.NotNull(gitCliManagerMock, "");

                // Action
                await gitCliManagerMock.GitLFSFetch(mockAgentTaskPluginExecutionContext, "repositoryPath", "remoteName", "refSpec", "additionalCmdLine", CancellationToken.None);

                // Assert
                Assert.Equal(2, gitCliManagerMock.GitCommandCallsOptions.Count);

                Assert.True(gitCliManagerMock.GitCommandCallsOptions.Contains("repositoryPath,checkout,refSpec -- .lfsconfig,additionalCmdLine"), "ExecuteGitCommandAsync should pass arguments properly to 'git checkout .lfsconfig' command");
                Assert.True(gitCliManagerMock.GitCommandCallsOptions.Contains("repositoryPath,lfs,fetch origin refSpec,additionalCmdLine"), "ExecuteGitCommandAsync should pass arguments properly to 'git lfs fetch' command");

            }
            finally
            {
                ArgUtil.ArgUtilInstance = originalArgUtilInstance;
            }
        }

        private sealed class ExecutingGitCliManager : GitCliManager
        {
            private const string PowerShellCommand =
                "-NoProfile -NonInteractive -Command \"[Console]::Out.WriteLine($env:TEST_GIT_STDOUT); [Console]::Error.WriteLine($env:TEST_GIT_STDERR)\"";

            public ExecutingGitCliManager(string executablePath, Dictionary<string, string> environment)
                : base(environment)
            {
                gitPath = executablePath;
            }

            public Task<int> ExecuteWithLoggedOutputAsync(
                AgentTaskPluginExecutionContext context,
                bool useAdditionalCommandLineOverload)
            {
                if (useAdditionalCommandLineOverload)
                {
                    return base.ExecuteGitCommandAsync(
                        context,
                        Environment.CurrentDirectory,
                        PowerShellCommand,
                        string.Empty,
                        "-NoLogo",
                        CancellationToken.None);
                }

                return base.ExecuteGitCommandAsync(
                    context,
                    Environment.CurrentDirectory,
                    $"-NoLogo {PowerShellCommand}",
                    string.Empty,
                    CancellationToken.None);
            }

            public Task<int> ExecuteWithCapturedOutputAsync(
                AgentTaskPluginExecutionContext context,
                IList<string> output)
            {
                return base.ExecuteGitCommandAsync(
                    context,
                    Environment.CurrentDirectory,
                    $"-NoLogo {PowerShellCommand}",
                    string.Empty,
                    output);
            }
        }

        private sealed class RecordingTraceWriter : ITraceWriter
        {
            public List<string> Messages { get; } = new List<string>();

            public void Info(string message, string operation = "")
            {
                Messages.Add(message);
            }

            public void Verbose(string message, string operation = "")
            {
                Messages.Add(message);
            }
        }
    }
}
