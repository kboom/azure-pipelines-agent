using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Agent.Plugins.Repository;
using Agent.Sdk;

namespace Test.L0.Plugin.TestGitSourceProvider
{
    public class MockGitCliManager : GitCliManager
    {
        public List<string> GitCommandCallsOptions = new List<string>();
        public List<string> GitFetchCalls = new List<string>();
        public Queue<int> GitFetchExitCodes = new Queue<int>();
        public bool IsLfsConfigExistsing = false;
        public Version GitVersionResult = new Version("2.30.2");
        public override Task<Version> GitVersion(AgentTaskPluginExecutionContext context)
        {
            return Task.FromResult(GitVersionResult);
        }

        public override Task<Version> GitLfsVersion(AgentTaskPluginExecutionContext context)
        {
            return Task.FromResult(new Version("2.30.2"));
        }

        public override Task<int> GitFetch(AgentTaskPluginExecutionContext context, string repositoryPath, string remoteName, int fetchDepth, IEnumerable<string> filters, bool fetchTags, List<string> refSpec, string additionalCommandLine, CancellationToken cancellationToken)
        {
            GitFetchCalls.Add($"{repositoryPath},{remoteName},{fetchDepth},{string.Join(" ", filters)},{fetchTags},{string.Join(" ", refSpec)},{additionalCommandLine}");
            return Task.FromResult(GitFetchExitCodes.Count > 0 ? GitFetchExitCodes.Dequeue() : 0);
        }

        protected override Task<int> ExecuteGitCommandAsync(AgentTaskPluginExecutionContext context, string repoRoot, string command, string options, IList<string> output)
        {
            return Task.FromResult(0);
        }

        protected override Task<int> ExecuteGitCommandAsync(AgentTaskPluginExecutionContext context, string repoRoot, string command, string options, string additionalCommandLine, CancellationToken cancellationToken)
        {
            GitCommandCallsOptions.Add($"{repoRoot},{command},{options},{additionalCommandLine}");
            if (command == "checkout" && options == "" && this.IsLfsConfigExistsing)
            {
                int returnCode = this.IsLfsConfigExistsing ? 0 : 1;
                return Task.FromResult(returnCode);
            }

            return Task.FromResult(0);
        }

        protected override Task<int> ExecuteGitCommandAsync(AgentTaskPluginExecutionContext context, string repoRoot, string command, string options, CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.FromResult(0);
        }
    }
}
