// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.VisualStudio.Services.Agent;
using Microsoft.VisualStudio.Services.Agent.Tests;
using Xunit;
using System.IO;
using System;
using Moq;
using Agent.Plugins.Repository;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.TeamFoundation.DistributedTask.WebApi;
using Pipelines = Microsoft.TeamFoundation.DistributedTask.Pipelines;
using Microsoft.VisualStudio.Services.Agent.Util;

namespace Test.L0.Plugin.TestGitSourceProvider;

public sealed class TestPluginGitSourceProviderL0
{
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
    public void ComputeBundleUriFetchArg_FreshFullUnfilteredClone_ReturnsBundleUriArg()
    {
        string arg = Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo"),
            isFreshClone: true,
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
            isFreshClone: true,
            fetchDepth: 0,
            hasExplicitFetchFilter: false);

        Assert.Equal("-c fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"", arg);
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_NullRepositoryUrl_ReturnsNull()
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            null,
            isFreshClone: true,
            fetchDepth: 0,
            hasExplicitFetchFilter: false));
    }

    [Theory]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [InlineData(true, 5, false)]  // shallow fetch -> full-history bundle is inappropriate
    [InlineData(true, 0, true)]   // partial/filtered clone -> bundle is unfiltered
    public void ComputeBundleUriFetchArg_UnsupportedScenarios_ReturnNull(bool isFreshClone, int fetchDepth, bool hasExplicitFetchFilter)
    {
        Assert.Null(Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo"),
            isFreshClone,
            fetchDepth,
            hasExplicitFetchFilter));
    }

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    public void ComputeBundleUriFetchArg_FullHistoryWorkspaceFetch_ReturnsBundleListArg()
    {
        string arg = Agent.Plugins.Repository.GitSourceProvider.ComputeBundleUriFetchArg(
            new Uri("https://dev.azure.com/test/_git/myrepo"),
            isFreshClone: false,
            fetchDepth: 0,
            hasExplicitFetchFilter: false);

        Assert.Equal("-c fetch.bundleURI=\"https://dev.azure.com/test/_git/myrepo/bundle-list\"", arg);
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

    [Fact]
    [Trait("Level", "L0")]
    [Trait("Category", "Plugin")]
    [Trait("SkipOn", "darwin")]
    [Trait("SkipOn", "linux")]
    public async Task GetSourceAsync_ShallowPackfileUriFetchFails_RetriesWithoutPackfileUriConfiguration()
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
            tc.Variables.Add("agent.UseGitShallowPackfileUris", "true");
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
            Assert.Contains("-c protocol.version=2 -c fetch.uriprotocols=https", initialFetch);
            Assert.DoesNotContain("protocol.version=2", fallbackFetch);
            Assert.DoesNotContain("fetch.uriprotocols=https", fallbackFetch);
            Assert.Equal(initialFetch.Replace("-c protocol.version=2 -c fetch.uriprotocols=https ", string.Empty), fallbackFetch);
            Assert.Contains($",False,+{sourceVersion}:refs/remotes/origin/{sourceVersion}", initialFetch);
            Assert.Contains("http.extraheader", fallbackFetch);
            Assert.DoesNotContain("fetch.uriprotocols=https", gitSourceProvider.GitCliManager.GitFetchCalls[2]);
            Assert.Contains($",True,+{sourceVersion}:refs/remotes/origin/{sourceVersion}", gitSourceProvider.GitCliManager.GitFetchCalls[3]);
            Assert.DoesNotContain("fetch.uriprotocols=https", gitSourceProvider.GitCliManager.GitFetchCalls[3]);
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
}
