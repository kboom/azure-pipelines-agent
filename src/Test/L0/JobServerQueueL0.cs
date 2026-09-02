// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.TeamFoundation.DistributedTask.WebApi;
using Moq;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Pipelines = Microsoft.TeamFoundation.DistributedTask.Pipelines;

namespace Microsoft.VisualStudio.Services.Agent.Tests
{
    public sealed class JobServerQueueL0
    {
        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void AgentVersionMetadataIsNotAnOutputVariable()
        {
            Guid jobId = Guid.NewGuid();
            var record = new TimelineRecord
            {
                Id = jobId,
            };
            record.Variables.Add(
                TaskWellKnownItems.AgentVersionTimelineVariable,
                new VariableValue("5.999.999"));

            Assert.False(JobServerQueue.ContainsOutputVariables(
                new[] { record },
                jobId));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void UserOutputVariableRemainsCritical()
        {
            Guid jobId = Guid.NewGuid();
            var record = new TimelineRecord
            {
                Id = jobId,
            };
            record.Variables.Add(
                TaskWellKnownItems.AgentVersionTimelineVariable,
                new VariableValue("5.999.999"));
            record.Variables.Add("task.result", new VariableValue("published"));

            Assert.True(JobServerQueue.ContainsOutputVariables(
                new[] { record },
                jobId));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void TaskOutputNamedAgentVersionRemainsCritical()
        {
            Guid jobId = Guid.NewGuid();
            var record = new TimelineRecord
            {
                Id = Guid.NewGuid(),
            };
            record.Variables.Add(
                TaskWellKnownItems.AgentVersionTimelineVariable,
                new VariableValue("task-output"));

            Assert.True(JobServerQueue.ContainsOutputVariables(
                new[] { record },
                jobId));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void RecordWithoutVariablesIsNotCritical()
        {
            Assert.False(JobServerQueue.ContainsOutputVariables(
                new List<TimelineRecord> { new TimelineRecord() },
                Guid.NewGuid()));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public async Task FailedAgentVersionUpdateDoesNotFailQueueShutdown()
        {
            using (var hostContext = new TestHostContext(this))
            {
                var queue = CreateQueueWithFailedTimelineUpdates(
                    hostContext,
                    out TimelineReference timeline,
                    out Guid jobId);
                var record = new TimelineRecord
                {
                    Id = jobId,
                };
                record.Variables.Add(
                    TaskWellKnownItems.AgentVersionTimelineVariable,
                    new VariableValue("5.999.999"));

                queue.QueueTimelineRecordUpdate(timeline.Id, record);

                await queue.ShutdownAsync();
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public async Task FailedOutputVariableUpdateFailsQueueShutdown()
        {
            using (var hostContext = new TestHostContext(this))
            {
                var queue = CreateQueueWithFailedTimelineUpdates(
                    hostContext,
                    out TimelineReference timeline,
                    out _);
                var record = new TimelineRecord
                {
                    Id = Guid.NewGuid(),
                };
                record.Variables.Add(
                    "task.result",
                    new VariableValue("published"));

                queue.QueueTimelineRecordUpdate(timeline.Id, record);

                await Assert.ThrowsAsync<AggregateException>(
                    () => queue.ShutdownAsync());
            }
        }

        private static JobServerQueue CreateQueueWithFailedTimelineUpdates(
            TestHostContext hostContext,
            out TimelineReference timeline,
            out Guid jobId)
        {
            var jobServer = new Mock<IJobServer>();
            jobServer
                .Setup(server => server.UpdateTimelineRecordsAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<IEnumerable<TimelineRecord>>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("update failed"));
            hostContext.SetSingleton(jobServer.Object);

            var queue = new JobServerQueue();
            queue.Initialize(hostContext);

            var plan = new TaskOrchestrationPlanReference
            {
                PlanId = Guid.NewGuid(),
                PlanType = "Build",
                ScopeIdentifier = Guid.NewGuid(),
            };
            timeline = new TimelineReference
            {
                Id = Guid.NewGuid(),
            };
            jobId = Guid.NewGuid();
            var jobRequest = new AgentJobRequestMessage(
                plan,
                timeline,
                jobId,
                "job",
                "job",
                new JobEnvironment(),
                new List<TaskInstance>());

            queue.Start(Pipelines.AgentJobRequestMessageUtil.Convert(jobRequest));
            return queue;
        }
    }
}
