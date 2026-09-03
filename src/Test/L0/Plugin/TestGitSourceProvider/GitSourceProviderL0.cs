// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.VisualStudio.Services.Agent;
using Microsoft.VisualStudio.Services.Agent.Tests;
using Xunit;
using System.IO;
using System;
using Moq;
using Agent.Plugins.Repository;
using Agent.Sdk;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.TeamFoundation.DistributedTask.WebApi;
using Pipelines = Microsoft.TeamFoundation.DistributedTask.Pipelines;
using Microsoft.VisualStudio.Services.Agent.Util;

namespace Test.L0.Plugin.TestGitSourceProvider;

public sealed class TestPluginGitSourceProviderL0
{
    private const string BundleListBootstrapSentinel = "AGENT_GIT_ARTIFACT_OFFLOAD bundle-list-bootstrap=requested";
    private const string ShallowPackfileUrisSentinel = "AGENT_GIT_ARTIFACT_OFFLOAD shallow-packfile-uris=requested";
    private const string ShallowUriFreeFallbackSentinel = "AGENT_GIT_ARTIFACT_OFFLOAD shallow-uri-free-fallback=1";
    private readonly Func<TestHostContext, string> getWorkFolder = hc => hc.GetDirectory(WellKnownDirectory.Work);
    private readonly string gitPath = Path.Combine("agenthomedirectory", "externals", "git", "cmd", "git.exe");
    private readonly string ffGitPath = Path.Combine("agenthomedirectory", "externals", "ff_git", "cmd", "git.exe");
    public static IEnumerable<object[]> FeatureFlagsStatusData => new List<object[]>
    {
        new object[] { true },
        new object[] { false },
    };

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    [MemberData(nameof(FeatureFlagsStatusData))]
    public async Task TestSetGitConfiguration(bool featureFlagsStatus)
    {
        using TestHostContext hc = new(this, $"FeatureFlagsStatus_{featureFlagsStatus}");
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        var gitCliManagerMock = new Mock<IGitCliManager>();

        var repositoryPath = Path.Combine(getWorkFolder(hc), "1", "testrepo");
        var featureFlagStatusString = featureFlagsStatus.ToString();
        var invocation = featureFlagsStatus ? Times.Once() : Times.Never();

        tc.Variables.Add("USE_GIT_SINGLE_THREAD", featureFlagStatusString);
        tc.Variables.Add("USE_GIT_LONG_PATHS", featureFlagStatusString);
        tc.Variables.Add("FIX_POSSIBLE_GIT_OUT_OF_MEMORY_PROBLEM", featureFlagStatusString);

        Agent.Plugins.Repository.GitSourceProvider gitSourceProvider = new Agent.Plugins.Repository.ExternalGitSourceProvider();
        await gitSourceProvider.SetGitFeatureFlagsConfiguration(tc, gitCliManagerMock.Object, repositoryPath);

        // Assert.
        gitCliManagerMock.Verify(x => x.GitConfig(tc, repositoryPath, "pack.threads", "1"), invocation);
        gitCliManagerMock.Verify(x => x.GitConfig(tc, repositoryPath, "core.longpaths", "true"), invocation);
        gitCliManagerMock.Verify(x => x.GitConfig(tc, repositoryPath, "http.postBuffer", "524288000"), invocation);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void TestSetWSICConnection()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());

        Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
        {
            CallBase = true
        };

        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));
        ArgUtil.ArgUtilInstance = argUtilInstanced.Object;

        var endpoint = new ServiceEndpoint()
        {
            Name = EndpointAuthorizationSchemes.WorkloadIdentityFederation,
            Id = Guid.NewGuid(),
            Authorization = new EndpointAuthorization()
            {
                Scheme = EndpointAuthorizationSchemes.WorkloadIdentityFederation,
                Parameters = {
                        { EndpointAuthorizationParameters.TenantId, "TestTenant"},
                        { EndpointAuthorizationParameters.ServicePrincipalId, "TestClientId"}
                    }
            }
        };
        var systemConnectionEndpoint = new ServiceEndpoint()
        {
            Name = WellKnownServiceEndpointNames.SystemVssConnection,
            Id = Guid.NewGuid(),
            Url = new Uri("https://dev.azure.com"),
            Authorization = new EndpointAuthorization()
            {
                Scheme = EndpointAuthorizationSchemes.OAuth,
                Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
            }
        };

        var repoEndpoint = new Pipelines.ServiceEndpointReference();
        repoEndpoint.Id = endpoint.Id;
        tc.Endpoints.Add(endpoint);
        tc.Endpoints.Add(systemConnectionEndpoint);
        tc.Repositories.Add(GetRepository(hc, "myrepo", "myrepo"));
        tc.Repositories[0].Endpoint = repoEndpoint;
        tc.Variables.Add("agent.workfolder", "agentworkfolder");
        tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
        var gitSourceProvider = new MockGitSoureProvider();
        gitSourceProvider.GetSourceAsync(tc, tc.Repositories[0], System.Threading.CancellationToken.None).GetAwaiter().GetResult();
        Assert.Contains("WorkloadIdentityFederation:WSICToken", tc.TaskVariables.GetValueOrDefault("repoUrlWithCred").Value);
        Assert.Contains("dev.azure.com/test/_git/myrepo", tc.TaskVariables.GetValueOrDefault("repoUrlWithCred").Value);
    }

    private Pipelines.RepositoryResource GetRepository(TestHostContext hostContext, String alias, String relativePath)
    {
        var workFolder = hostContext.GetDirectory(WellKnownDirectory.Work);
        var repo = new Pipelines.RepositoryResource()
        {
            Alias = alias,
            Type = Pipelines.RepositoryTypes.Git,
            Url = new Uri($"https://dev.azure.com/test/_git/{alias}")
        };
        repo.Properties.Set<string>(Pipelines.RepositoryPropertyNames.Path, Path.Combine(workFolder, "1", relativePath));

        return repo;
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_FullUnfilteredFetch_ReturnsBundleUriArg()
    {
        string arg = Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo"),
            fetchDepth: 0,
            hasExplicitFetchFilter: false);

        Assert.Equal("-c fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"", arg);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_RepositoryUrlWithTrailingSlash_DoesNotDoubleSlash()
    {
        string arg = Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo/"),
            fetchDepth: 0,
            hasExplicitFetchFilter: false);

        Assert.Equal("-c fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"", arg);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_RepositoryUrlWithUserInfo_RemovesUserInfo()
    {
        string arg = Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://build@dev.azure.com/test/_git/myrepo"),
            fetchDepth: 0,
            hasExplicitFetchFilter: false);

        Assert.Equal(
            "-c fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"",
            arg);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_NullRepositoryUrl_ReturnsNull()
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            null,
            fetchDepth: 0,
            hasExplicitFetchFilter: false));
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(5, false)]  // shallow fetch -> full-history bundle is inappropriate
    [InlineData(0, true)]   // partial/filtered clone -> bundle is unfiltered
    public void ComputeBundleUriFetchArg_UnsupportedScenarios_ReturnNull(int fetchDepth, bool hasExplicitFetchFilter)
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo"),
            fetchDepth,
            hasExplicitFetchFilter));
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriFetchArgs_FreshDepthOneUnfiltered_ReturnsV2HttpsArgs()
    {
        string args = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: 1,
            hasExplicitFetchFilter: false);

        Assert.Equal("-c protocol.version=2 -c fetch.uriprotocols=https", args);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriFetchArgs_DevFabricHttpEnabled_IncludesHttp()
    {
        string args = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: 1,
            hasExplicitFetchFilter: false,
            allowHttpForDevFabric: true);

        Assert.Equal("-c protocol.version=2 -c fetch.uriprotocols=https,http", args);
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(false, 1, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, 2, false)]
    [InlineData(true, 1, true)]
    public void ComputeShallowPackfileUriFetchArgs_UnsupportedScenarios_ReturnNull(bool isFreshClone, int fetchDepth, bool hasExplicitFetchFilter)
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone,
            fetchDepth,
            hasExplicitFetchFilter));
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriTagFetchSpecs_PreservesCommitRef()
    {
        var snapshotSpecs = new[]
        {
            "+5ca3401e4e6b216012d8fc191da6ef54e77f3db0:refs/remotes/origin/5ca3401e4e6b216012d8fc191da6ef54e77f3db0",
        };

        List<string> tagFetchSpecs = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriTagFetchSpecs(snapshotSpecs);

        Assert.Equal(snapshotSpecs, tagFetchSpecs);
    }

    // ---- Phase 11f1: additive shallow-packfile-URI depths (depth-one is always preserved) ----

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParseAdditionalShallowPackfileUriDepths_EmptyOrUnset_ReturnsTrueEmpty(string raw)
    {
        bool ok = Agent.Plugins.Repository.GitSourceProvider.TryParseAdditionalShallowPackfileUriDepths(raw, out HashSet<int> depths);

        Assert.True(ok);
        Assert.Empty(depths);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void TryParseAdditionalShallowPackfileUriDepths_Valid_ParsesSet()
    {
        bool ok = Agent.Plugins.Repository.GitSourceProvider.TryParseAdditionalShallowPackfileUriDepths("10,50", out HashSet<int> depths);

        Assert.True(ok);
        Assert.Equal(new HashSet<int> { 10, 50 }, depths);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void TryParseAdditionalShallowPackfileUriDepths_WhitespaceAndDuplicatesAndTrailingComma_Accepted()
    {
        bool ok = Agent.Plugins.Repository.GitSourceProvider.TryParseAdditionalShallowPackfileUriDepths(" 1 , 10 ,10, ,50, ", out HashSet<int> depths);

        Assert.True(ok);
        Assert.Equal(new HashSet<int> { 1, 10, 50 }, depths);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void TryParseAdditionalShallowPackfileUriDepths_OneTenFifty_Accepted()
    {
        bool ok = Agent.Plugins.Repository.GitSourceProvider.TryParseAdditionalShallowPackfileUriDepths("1,10,50", out HashSet<int> depths);

        Assert.True(ok);
        Assert.Equal(new HashSet<int> { 1, 10, 50 }, depths);
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData("abc")]
    [InlineData("10,abc")]
    [InlineData("0")]
    [InlineData("10,0")]
    [InlineData("-5")]
    [InlineData("10,-5")]
    [InlineData("99999999999")]
    [InlineData("1.5")]
    public void TryParseAdditionalShallowPackfileUriDepths_Malformed_FailsClosed(string raw)
    {
        bool ok = Agent.Plugins.Repository.GitSourceProvider.TryParseAdditionalShallowPackfileUriDepths(raw, out HashSet<int> depths);

        Assert.False(ok);
        Assert.Empty(depths);
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(10)]
    [InlineData(50)]
    public void ComputeShallowPackfileUriFetchArgs_AdditionalAllowedDepth_ReturnsV2HttpsArgs(int fetchDepth)
    {
        string args = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: fetchDepth,
            hasExplicitFetchFilter: false,
            allowHttpForDevFabric: false,
            additionalAllowedDepths: new HashSet<int> { 10, 50 });

        Assert.Equal("-c protocol.version=2 -c fetch.uriprotocols=https", args);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriFetchArgs_AdditionalDepthWithDevFabricHttp_IncludesHttp()
    {
        string args = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: 10,
            hasExplicitFetchFilter: false,
            allowHttpForDevFabric: true,
            additionalAllowedDepths: new HashSet<int> { 10, 50 });

        Assert.Equal("-c protocol.version=2 -c fetch.uriprotocols=https,http", args);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriFetchArgs_DepthOne_AlwaysEligibleEvenWithEmptyAdditionalSet()
    {
        string args = Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: 1,
            hasExplicitFetchFilter: false,
            allowHttpForDevFabric: false,
            additionalAllowedDepths: new HashSet<int>());

        Assert.Equal("-c protocol.version=2 -c fetch.uriprotocols=https", args);
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    // Non-allowlisted depth, fresh=false, and explicit filter all decline at additional depths.
    [InlineData(true, 25, false)]
    [InlineData(false, 10, false)]
    [InlineData(true, 10, true)]
    public void ComputeShallowPackfileUriFetchArgs_AdditionalDepthUnsupportedScenarios_ReturnNull(bool isFreshClone, int fetchDepth, bool hasExplicitFetchFilter)
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone,
            fetchDepth,
            hasExplicitFetchFilter,
            allowHttpForDevFabric: false,
            additionalAllowedDepths: new HashSet<int> { 10, 50 }));
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeShallowPackfileUriFetchArgs_AdditionalDepthWithoutAllowlist_ReturnsNull()
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeShallowPackfileUriFetchArgs(
            isFreshClone: true,
            fetchDepth: 10,
            hasExplicitFetchFilter: false));
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 10)]
    [InlineData(false, true, 50)]
    public void BuildGitArtifactTelemetryProperties_IncludesFetchDepthAndTruth(bool retried, bool succeeded, int fetchDepth)
    {
        Dictionary<string, string> props = Agent.Plugins.Repository.GitSourceProvider.BuildGitArtifactTelemetryProperties(
            useBundleList: false,
            useShallowPackfileUris: true,
            retriedWithoutShallowPackfileUris: retried,
            succeeded: succeeded,
            fetchDepth: fetchDepth);

        Assert.Equal(fetchDepth.ToString(System.Globalization.CultureInfo.InvariantCulture), props["FetchDepth"]);
        Assert.Equal(retried.ToString(), props["RetriedWithoutShallowPackfileUris"]);
        Assert.Equal(succeeded.ToString(), props["FetchSucceeded"]);
        Assert.Equal("True", props["ShallowPackfileUrisRequested"]);
        Assert.Equal("False", props["BundleListRequested"]);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void BuildGitArtifactTelemetryProperties_EmitsRepositoryAttributionOnlyForAzureReposGuid()
    {
        Dictionary<string, string> azureRepos = Agent.Plugins.Repository.GitSourceProvider.BuildGitArtifactTelemetryProperties(
            useBundleList: false,
            useShallowPackfileUris: true,
            retriedWithoutShallowPackfileUris: false,
            succeeded: true,
            fetchDepth: 10,
            repositoryType: Pipelines.RepositoryTypes.Git,
            repositoryId: "{05BBFF1A-AC43-4A40-A1C1-99F4E17E61DD}");

        Assert.Equal(Pipelines.RepositoryTypes.Git, azureRepos["RepositoryType"]);
        Assert.Equal("05bbff1a-ac43-4a40-a1c1-99f4e17e61dd", azureRepos["RepositoryId"]);

        Dictionary<string, string> externalGuid = Agent.Plugins.Repository.GitSourceProvider.BuildGitArtifactTelemetryProperties(
            useBundleList: false,
            useShallowPackfileUris: true,
            retriedWithoutShallowPackfileUris: false,
            succeeded: true,
            fetchDepth: 10,
            repositoryType: Pipelines.RepositoryTypes.GitHub,
            repositoryId: "05bbff1a-ac43-4a40-a1c1-99f4e17e61dd");

        Assert.Equal(Pipelines.RepositoryTypes.GitHub, externalGuid["RepositoryType"]);
        Assert.False(externalGuid.ContainsKey("RepositoryId"));

        Dictionary<string, string> emptyGuid = Agent.Plugins.Repository.GitSourceProvider.BuildGitArtifactTelemetryProperties(
            useBundleList: false,
            useShallowPackfileUris: true,
            retriedWithoutShallowPackfileUris: false,
            succeeded: true,
            fetchDepth: 10,
            repositoryType: Pipelines.RepositoryTypes.Git,
            repositoryId: Guid.Empty.ToString());

        Assert.False(emptyGuid.ContainsKey("RepositoryId"));
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_ShallowPackfileUriFetchFails_RetriesWithoutPackfileUriConfiguration()
    {
        using TestHostContext hc = new(this);
        var trace = new RecordingTraceWriter();
        MockAgentTaskPluginExecutionContext tc = new(trace);
        Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
        {
            CallBase = true
        };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_SHALLOW_PACKFILE_URIS", "true");
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchDepth] = "1";
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchTags] = "true";
            tc.Endpoints.Add(new ServiceEndpoint()
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization()
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            const string sourceVersion = "5ca3401e4e6b216012d8fc191da6ef54e77f3db0";
            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");
            repository.Version = sourceVersion;

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsFetchingCommitBySha1Hash = true,
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(1);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(tc, repository, System.Threading.CancellationToken.None);

            Assert.Equal(4, gitSourceProvider.GitCliManager.GitFetchCalls.Count);
            string initialFetch = gitSourceProvider.GitCliManager.GitFetchCalls[0];
            string fallbackFetch = gitSourceProvider.GitCliManager.GitFetchCalls[1];
            Assert.Equal(
                2,
                gitSourceProvider.GitCliManager.GitFetchCalls.Count(
                    call => call.Contains($",False,+{sourceVersion}:refs/remotes/origin/{sourceVersion}")));
            Assert.Contains("-c protocol.version=2 -c fetch.uriprotocols=https", initialFetch);
            Assert.DoesNotContain("protocol.version=2", fallbackFetch);
            Assert.DoesNotContain("fetch.uriprotocols=https", fallbackFetch);
            Assert.Equal(initialFetch.Replace("-c protocol.version=2 -c fetch.uriprotocols=https ", string.Empty), fallbackFetch);
            Assert.Contains($",False,+{sourceVersion}:refs/remotes/origin/{sourceVersion}", initialFetch);
            Assert.Contains(
                "http.https://dev.azure.com/test/_git/myrepo.extraheader",
                initialFetch);
            Assert.Contains(
                "http.https://dev.azure.com/test/_git/myrepo.extraheader",
                fallbackFetch);
            Assert.DoesNotContain("--config-env=http.extraheader=", initialFetch);
            Assert.All(
                gitSourceProvider.GitCliManager.GitFetchCalls.Skip(2),
                call => Assert.DoesNotContain("fetch.uriprotocols=", call));
            Assert.Contains($",True,+{sourceVersion}:refs/remotes/origin/{sourceVersion}", gitSourceProvider.GitCliManager.GitFetchCalls[3]);
            Assert.Equal(1, trace.Messages.Count(message => message == ShallowPackfileUrisSentinel));
            Assert.Equal(1, trace.Messages.Count(message => message == ShallowUriFreeFallbackSentinel));
            Assert.DoesNotContain(BundleListBootstrapSentinel, trace.Messages);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_NonPackfileUriFetchFails_DoesNotRetry()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
        {
            CallBase = true
        };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchDepth] = "1";
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchTags] = "false";
            tc.Endpoints.Add(new ServiceEndpoint()
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization()
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");

            MockGitSoureProvider gitSourceProvider = new();
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(1);

            await Assert.ThrowsAsync<InvalidOperationException>(() => gitSourceProvider.GetSourceAsync(tc, repository, System.Threading.CancellationToken.None));

            Assert.Single(gitSourceProvider.GitCliManager.GitFetchCalls);
            Assert.DoesNotContain("protocol.version=2", gitSourceProvider.GitCliManager.GitFetchCalls[0]);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_AdditionalDepthAllowed_RequestsUriArgsRetryKeepsDepthAndTelemetryHasFetchDepth()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
        {
            CallBase = true
        };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_SHALLOW_PACKFILE_URIS", "true");
            tc.Variables.Add("AGENT_ADDITIONAL_GIT_SHALLOW_PACKFILE_URI_DEPTHS", "10,50");
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchDepth] = "10";
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchTags] = "true";
            tc.Endpoints.Add(new ServiceEndpoint()
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization()
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            const string sourceVersion = "5ca3401e4e6b216012d8fc191da6ef54e77f3db0";
            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");
            repository.Version = sourceVersion;

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsFetchingCommitBySha1Hash = true,
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(1);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(tc, repository, System.Threading.CancellationToken.None);

            string initialFetch = gitSourceProvider.GitCliManager.GitFetchCalls[0];
            string fallbackFetch = gitSourceProvider.GitCliManager.GitFetchCalls[1];
            // depth 10 is additionally allowed, so the initial fetch requests packfile URIs at depth 10.
            Assert.Contains("-c protocol.version=2 -c fetch.uriprotocols=https", initialFetch);
            Assert.Contains(",origin,10,", initialFetch);
            // fallback removes only the URI config and keeps the same fetch depth.
            Assert.DoesNotContain("fetch.uriprotocols=https", fallbackFetch);
            Assert.DoesNotContain("protocol.version=2", fallbackFetch);
            Assert.Contains(",origin,10,", fallbackFetch);

            // GitArtifactOffload telemetry carries FetchDepth end-to-end (exact truth covered by the pure builder test).
            // The trace file is still open for writing by the host listener, so open it with shared read/write.
            string traceText;
            using (var traceStream = new FileStream(hc.TraceFileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var traceReader = new StreamReader(traceStream))
            {
                traceText = traceReader.ReadToEnd();
            }
            Assert.Contains("GitArtifactOffload", traceText);
            Assert.Contains("FetchDepth", traceText);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_AdditionalDepthNotAllowed_StaysOrdinaryNoUriArgs()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        Mock<ArgUtilInstanced> argUtilInstanced = new Mock<ArgUtilInstanced>()
        {
            CallBase = true
        };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_SHALLOW_PACKFILE_URIS", "true");
            // No AdditionalGitShallowPackfileUriDepths => depth-one only; depth 10 stays ordinary.
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchDepth] = "10";
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchTags] = "false";
            tc.Endpoints.Add(new ServiceEndpoint()
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization()
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");

            MockGitSoureProvider gitSourceProvider = new();
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(tc, repository, System.Threading.CancellationToken.None);

            Assert.DoesNotContain("fetch.uriprotocols=https", gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.DoesNotContain("protocol.version=2", gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.Contains(",origin,10,", gitSourceProvider.GitCliManager.GitFetchCalls[0]);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_NonAzureReposOrigin_DoesNotRequestShallowPackfileUris()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        var argUtilInstanced = new Mock<ArgUtilInstanced> { CallBase = true };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_SHALLOW_PACKFILE_URIS", "true");
            tc.Inputs[Pipelines.PipelineConstants.CheckoutTaskInputs.FetchDepth] = "1";
            tc.Endpoints.Add(new ServiceEndpoint
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Type = Pipelines.RepositoryTypes.GitHub;
            repository.Url = new Uri("https://github.com/contoso/myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(
                tc,
                repository,
                System.Threading.CancellationToken.None);

            Assert.DoesNotContain(
                "fetch.uriprotocols=https",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.DoesNotContain(
                "protocol.version=2",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_NonAzureReposOrigin_DoesNotRequestBundleUri()
    {
        using TestHostContext hc = new(this);
        MockAgentTaskPluginExecutionContext tc = new(hc.GetTrace());
        var argUtilInstanced = new Mock<ArgUtilInstanced> { CallBase = true };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_BUNDLE_URI", "true");
            tc.Endpoints.Add(new ServiceEndpoint
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Type = Pipelines.RepositoryTypes.GitHub;
            repository.Url = new Uri("https://github.com/contoso/myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(
                tc,
                repository,
                System.Threading.CancellationToken.None);

            Assert.DoesNotContain(
                "fetch.bundleURI=",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_AzureReposReusedFullHistory_RequestsBundleUri()
    {
        using TestHostContext hc = new(this);
        var trace = new RecordingTraceWriter();
        MockAgentTaskPluginExecutionContext tc = new(trace);
        var argUtilInstanced = new Mock<ArgUtilInstanced> { CallBase = true };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_BUNDLE_URI", "true");
            tc.Endpoints.Add(new ServiceEndpoint
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Type = Pipelines.RepositoryTypes.Git.ToUpperInvariant();
            repository.Url = new Uri("https://build@dev.azure.com/test/_git/myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");
            Directory.CreateDirectory(
                Path.Combine(
                    repository.Properties.Get<string>(Pipelines.RepositoryPropertyNames.Path),
                    ".git"));

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(0);

            await gitSourceProvider.GetSourceAsync(
                tc,
                repository,
                System.Threading.CancellationToken.None);

            Assert.Contains(
                "fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.Contains(
                "-c http.https://dev.azure.com/test/_git/myrepo.followRedirects=true",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.Contains(
                "http.https://dev.azure.com/test/_git/myrepo.extraheader",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.DoesNotContain(
                "--config-env=http.extraheader=",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.Equal(1, trace.Messages.Count(message => message == BundleListBootstrapSentinel));
            Assert.DoesNotContain(ShallowPackfileUrisSentinel, trace.Messages);
            Assert.DoesNotContain(ShallowUriFreeFallbackSentinel, trace.Messages);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
        }
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_BundleListFetchFails_DoesNotUseAgentFallback()
    {
        using TestHostContext hc = new(this);
        var trace = new RecordingTraceWriter();
        MockAgentTaskPluginExecutionContext tc = new(trace);
        var argUtilInstanced = new Mock<ArgUtilInstanced> { CallBase = true };
        argUtilInstanced.Setup(x => x.File(gitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.File(ffGitPath, "gitPath")).Callback(() => { });
        argUtilInstanced.Setup(x => x.Directory("agentworkfolder", "agent.workfolder"));

        var originalArgUtilInstance = ArgUtil.ArgUtilInstance;
        try
        {
            ArgUtil.ArgUtilInstance = argUtilInstanced.Object;
            tc.Variables.Add("agent.homedirectory", "agenthomedirectory");
            tc.Variables.Add("agent.workfolder", "agentworkfolder");
            tc.Variables.Add("AGENT_USE_GIT_BUNDLE_URI", "true");
            tc.Endpoints.Add(new ServiceEndpoint
            {
                Name = WellKnownServiceEndpointNames.SystemVssConnection,
                Url = new Uri("https://dev.azure.com"),
                Authorization = new EndpointAuthorization
                {
                    Scheme = EndpointAuthorizationSchemes.OAuth,
                    Parameters = { { EndpointAuthorizationParameters.AccessToken, "Test" } }
                }
            });

            Pipelines.RepositoryResource repository = GetRepository(hc, "myrepo", "myrepo");
            repository.Type = Pipelines.RepositoryTypes.Git.ToUpperInvariant();
            repository.Url = new Uri("https://build@dev.azure.com/test/_git/myrepo");
            repository.Properties.Set(Pipelines.RepositoryPropertyNames.Ref, "refs/heads/main");
            Directory.CreateDirectory(
                Path.Combine(
                    repository.Properties.Get<string>(Pipelines.RepositoryPropertyNames.Path),
                    ".git"));

            MockGitSoureProvider gitSourceProvider = new()
            {
                SupportsAuthHeader = true
            };
            gitSourceProvider.GitCliManager.GitVersionResult = new Version(2, 49);
            gitSourceProvider.GitCliManager.GitFetchExitCodes.Enqueue(1);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => gitSourceProvider.GetSourceAsync(
                    tc,
                    repository,
                    System.Threading.CancellationToken.None));

            Assert.Single(gitSourceProvider.GitCliManager.GitFetchCalls);
            Assert.Contains(
                "fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"",
                gitSourceProvider.GitCliManager.GitFetchCalls[0]);
            Assert.Equal(1, trace.Messages.Count(message => message == BundleListBootstrapSentinel));
            Assert.DoesNotContain(ShallowPackfileUrisSentinel, trace.Messages);
            Assert.DoesNotContain(ShallowUriFreeFallbackSentinel, trace.Messages);
        }
        finally
        {
            ArgUtil.ArgUtilInstance = originalArgUtilInstance;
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
