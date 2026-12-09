using System.Linq.Expressions;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Notifications;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// Services taking IAuthorizer cover every service a page runs (OperationAuthorizationTests); found by reflection so
// a new method or service is checked without a new test.
[TestClass]
public sealed class ServiceRoleCheckTests
{
    private static readonly SettingDefinition<bool> SampleSetting = new("test.flag", defaultValue: false);

    private static readonly Dictionary<Type, object> SampleArguments = new()
    {
        [typeof(InventoryItemFilter)] = new InventoryItemFilter(),
        [typeof(PageRequest<InventoryItemSort>)] = new PageRequest<InventoryItemSort>(0, null, InventoryItemSort.Name, Descending: false),
        [typeof(IReadOnlyDictionary<string, Domain.Requests.ParameterProvenance>)] = new Dictionary<string, Domain.Requests.ParameterProvenance>(StringComparer.Ordinal),
        [typeof(ConfirmDraftTargetCommand)] = new ConfirmDraftTargetCommand(Guid.NewGuid(), 1, 1),
        [typeof(SaveDraftCommand)] = new SaveDraftCommand(Guid.NewGuid(), 1),
        [typeof(StartDraftForRequestCommand)] = new StartDraftForRequestCommand(Guid.NewGuid(), 1, 1),
        [typeof(int)] = 1,
        [typeof(bool)] = true,
        [typeof(Guid)] = Guid.Parse("00000000-0000-0000-0000-0000000000b1"),
        [typeof(string)] = "ana",
        [typeof(IReadOnlyCollection<int>)] = new[] { 1 },
        [typeof(CreateProjectCommand)] = new CreateProjectCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c1"), "payments", "Payments"),
        [typeof(RenameProjectCommand)] = new RenameProjectCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c2"), 1, 0, "Payments"),
        [typeof(DeleteProjectCommand)] = new DeleteProjectCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c3"), 1, 0),
        [typeof(AddEnvironmentCommand)] = new AddEnvironmentCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c4"), 1, 0, "Production", Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test", EnvironmentKind.Prod, true),
        [typeof(ChangeEnvironmentCommand)] = new ChangeEnvironmentCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c5"), 1, 0, "Production", Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test", EnvironmentKind.Prod, true),
        [typeof(RemoveEnvironmentCommand)] = new RemoveEnvironmentCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c6"), 1, 0),
        [typeof(AddMemberCommand)] = new AddMemberCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c7"), 1, 0, Guid.Parse("00000000-0000-0000-0000-0000000000d1")),
        [typeof(RemoveMemberCommand)] = new RemoveMemberCommand(Guid.Parse("00000000-0000-0000-0000-0000000000c8"), 1, 0),
        [typeof(QueuePreviewCommand)] = new QueuePreviewCommand(1, 1, Guid.Parse("00000000-0000-0000-0000-0000000000c9")),
        [typeof(DeploymentInputs)] = new DeploymentInputs(
            BlueprintRegistry.StoragePrivate.Key,
            BlueprintRegistry.StoragePrivate.Version,
            "payments",
            1,
            "Production",
            ResourceGroupScope.Create(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test"),
            1,
            new Dictionary<string, string?> { ["accountName"] = "stpayments01", ["sku"] = "Standard_LRS" }),
        [typeof(StackSettings)] = StackSettings.Default,
        [typeof(CreateChangeRequestCommand)] = new CreateChangeRequestCommand(Guid.Parse("00000000-0000-0000-0000-0000000000ca"), 1, BlueprintRegistry.StoragePrivate.Key, "stpayments01"),
        [typeof(AddRequestVersionCommand)] = new AddRequestVersionCommand(Guid.Parse("00000000-0000-0000-0000-0000000000cb"), 1, 0),
        [typeof(ChangeRequestStepCommand)] = new ChangeRequestStepCommand(Guid.Parse("00000000-0000-0000-0000-0000000000cc"), 1, 0),
        [typeof(DecideRequestCommand)] = new DecideRequestCommand(Guid.Parse("00000000-0000-0000-0000-0000000000cd"), 1, 0, new string('a', 64)),
        [typeof(SendMessage)] = new SendMessage(null, Guid.Parse("00000000-0000-0000-0000-0000000000ce"), "Hello."),
        [typeof(SettingDefinition<bool>)] = SampleSetting,
        [typeof(ChangeSettingCommand<bool>)] = new ChangeSettingCommand<bool>(SampleSetting, Guid.Parse("00000000-0000-0000-0000-0000000000cf"), 0, true, "Turned on."),
        [typeof(StartSubmitCheckCommand)] = new StartSubmitCheckCommand(Guid.Parse("00000000-0000-0000-0000-0000000000d2"), 1),
        [typeof(OpenForReviewCommand)] = new OpenForReviewCommand(Guid.Parse("00000000-0000-0000-0000-0000000000d6"), 1),
        [typeof(AnswerFindingCommand)] = new AnswerFindingCommand(Guid.Parse("00000000-0000-0000-0000-0000000000d3"), 1, 1, "Mine.", YesProduction: false),
        [typeof(AcknowledgeFindingsCommand)] = new AcknowledgeFindingsCommand(Guid.Parse("00000000-0000-0000-0000-0000000000d4"), 1, 1),
        [typeof(RunRequestCommand)] = new RunRequestCommand(Guid.Parse("00000000-0000-0000-0000-0000000000d0"), 1, 0, new string('a', 64)),
    };

    // "Touches nothing" holds only for ports this test replaces with a counting fake.
    private static readonly HashSet<Type> CountedConstructorParameters =
    [
        typeof(IAuthorizer),
        typeof(IInventoryItemRepository),
        typeof(IInventoryScanRepository),
        typeof(IInventoryRunRepository),
        typeof(IInventoryRemovalRefusalRepository),
        typeof(IAuditEntryRepository),
        typeof(IUnitOfWork),
        typeof(IInventorySyncTrigger),
        typeof(IActionGuard),
        typeof(IProjectRepository),
        typeof(IProjectEnvironmentRepository),
        typeof(IProjectMemberRepository),
        typeof(IChangeRequestRepository),
        typeof(IEntraPeopleSearch),
        typeof(IAzureScopeDirectory),
        typeof(IAzureNameCheck),
        typeof(IPreviewRunRepository),
        typeof(IPreviewQueueTrigger),
        typeof(IRequestEventPublisher),
        typeof(ScriptDownloadTokens),
        typeof(INotificationRepository),
        typeof(IUserRepository),
        typeof(IConversationRepository),
        typeof(IRunVerificationRepository),
        typeof(IPlatformRunRepository),
        typeof(IPlatformSettingRepository),
        typeof(IReviewRepository),
        typeof(IInventoryToolReads),
        typeof(IDeploymentExecutor),
        typeof(IPreviewService),
        typeof(IRunVerificationReader),
    ];

    // Hold no data a role check protects: the signed-in user the authorizer itself reads, the scope the role table gives
    // that same user, the clock, the groups the host's configuration lists, and the template gate, the secret scanner and the
    // script generator, which only read or build the text they are handed; the notifications', the chat gate's and the name
    // check's loggers only write; the chat's limits and whether the host serves the Internal Agent API are configuration, and its
    // turn signal only wakes this process's waiting claims, as its conversation notifier only wakes this process's open chats.
    private static readonly HashSet<Type> AmbientConstructorParameters =
    [
        typeof(ICurrentUser), typeof(IVisibleScopeResolver), typeof(TimeProvider), typeof(InventoryConfiguredGroups), typeof(TemplateGate),
        typeof(Application.Secrets.ISecretScanner), typeof(DeploymentScriptGenerator), typeof(Microsoft.Extensions.Logging.ILogger<RequestNotifications>),
        typeof(Microsoft.Extensions.Logging.ILogger<AgentMessageGate>), typeof(Microsoft.Extensions.Logging.ILogger<RequestNameChecks>), typeof(AgentLimits), typeof(AgentTurnSignal),
        typeof(AgentChatAvailability), typeof(AgentConversationNotifier),
    ];

    // Reach data only through what they take, which this test checks in turn.
    private static readonly HashSet<Type> CountedThroughTheirPorts =
        [typeof(InventoryGroups), typeof(RequestNotifications), typeof(RequestDraftNotices), typeof(NotificationItems), typeof(RequestRunRecorder), typeof(RequestRetries), typeof(ApprovedScripts), typeof(RequestNameChecks),
        typeof(AgentNewTurnCheck), typeof(AgentMessageGate), typeof(AgentSendStore), typeof(VerificationQueuing), typeof(SettingStore), typeof(AgentChat),
        typeof(SubmitCheckGate), typeof(RequesterChains), typeof(SubmitChecks), typeof(SubmitCheckAnswers), typeof(ReviewChainStarter), typeof(ReviewedVersions),
        typeof(ReviewStepEnds), typeof(ReviewStepInputs), typeof(Application.Conversations.Tools.DraftsGetTool), typeof(ChatDraftTargets), typeof(ChatDraftRequests), typeof(ChatDraftStarts),
        typeof(ChangeRequestDrafts), typeof(Application.Previews.RequestPreviews),
        typeof(PlatformRunChecks), typeof(PlatformRunRecorder), typeof(PlatformRunQueuing), typeof(PreviewExecution)];

    // Closed list (docs/17 "Security patterns in code"): job-only services that take IAuthorizer to ask it for the internal API
    // ticket's roles; no page runs them, which OperationAuthorizationTests holds with the same list.
    private static readonly HashSet<Type> JobOnlyServices = [typeof(Application.Conversations.Tools.AgentToolRunner)];

    public TestContext TestContext { get; set; } = null!;

    public static IEnumerable<object[]> ServiceMethods =>
        ServicesTakingTheAuthorizer().SelectMany(service => PublicMethods(service).Select(method => new object[] { service.FullName!, Signature(method) }));

    [TestMethod]
    public void TheServicesTheInventoryPageRunsAreChecked()
    {
        var services = ServicesTakingTheAuthorizer().ToList();

        Assert.Contains(typeof(InventoryQueries), services);
        Assert.Contains(typeof(InventoryScanRequests), services);
        Assert.Contains(typeof(ProjectAdministration), services);
        Assert.Contains(typeof(ProjectMemberSearch), services);
        Assert.Contains(typeof(EnvironmentScopeChoices), services);
        Assert.Contains(typeof(ChangeRequestDrafts), services);
        Assert.Contains(typeof(ChangeRequestApprovals), services);
        Assert.Contains(typeof(ChangeRequestViews), services);
        Assert.Contains(typeof(ChangeRequestDownloads), services);
        Assert.Contains(typeof(ChangeRequestRuns), services);
        Assert.Contains(typeof(RequestNameChecks), services);
        Assert.Contains(typeof(NotificationInbox), services);
        Assert.Contains(typeof(AgentChat), services);
        Assert.Contains(typeof(PlatformSettings), services);
        Assert.Contains(typeof(SubmitCheckViews), services);
    }

    [TestMethod]
    public void APortATypeCountedThroughItsPortsTakesIsCheckedToo()
    {
        var uncounted = UncountedDependencies(typeof(ServiceOverAnExemptedType), [typeof(ExemptedType)]);

        Assert.AreEqual(typeof(IInventoryReader).FullName, Assert.ContainsSingle(uncounted));
    }

    [TestMethod]
    [DynamicData(nameof(ServiceMethods))]
    public async Task EveryServiceMethodRunFromACircuitWithoutAnAppRoleIsForbiddenAndTouchesNothing(string service, string method)
    {
        var serviceType = ServicesTakingTheAuthorizer().Single(type => type.FullName == service);
        var methodInfo = Closed(PublicMethods(serviceType).Single(candidate => Signature(candidate) == method));
        AssertEveryDependencyIsCounted(serviceType);
        var awaitResult = AwaiterFor(methodInfo);
        var arguments = ArgumentsFor(methodInfo, TestContext.CancellationToken);
        var inventory = new InMemoryInventory().WithResource("app-one");
        var trigger = new TouchCountingSyncTrigger();
        var directory = new CountingEntraDirectory();
        var people = new CountingPeopleSearch();
        var scopes = new CountingScopeDirectory();
        var names = new CountingNameCheck();
        var unitOfWork = new TouchCountingUnitOfWork();
        var previews = new CountingPreviewRuns();
        var requestEvents = new CountingRequestEvents();
        var notifications = new CountingNotifications();
        var users = new CountingUsers(new InMemoryUserRepository());
        var conversations = new CountingConversations();
        var verifications = new CountingVerifications();
        var platformRuns = new CountingPlatformRuns();
        var settings = new CountingSettings();
        var (reviewPort, reviews) = CountingPort.Create<IReviewRepository>();
        var (toolReadPort, toolReads) = CountingPort.Create<IInventoryToolReads>();
        var azure = new CountingAzureCalls();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            trigger.Replace(services);
            services.RemoveAll<IEntraDirectory>();
            services.AddSingleton<IEntraDirectory>(directory);
            services.RemoveAll<IEntraPeopleSearch>();
            services.AddSingleton<IEntraPeopleSearch>(people);
            services.RemoveAll<IAzureScopeDirectory>();
            services.AddSingleton<IAzureScopeDirectory>(scopes);
            services.RemoveAll<IAzureNameCheck>();
            services.AddSingleton<IAzureNameCheck>(names);
            previews.Replace(services);
            requestEvents.Replace(services);
            services.RemoveAll<INotificationRepository>();
            services.AddSingleton<INotificationRepository>(notifications);
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(users);
            services.RemoveAll<IConversationRepository>();
            services.AddSingleton<IConversationRepository>(conversations);
            services.RemoveAll<IRunVerificationRepository>();
            services.AddSingleton<IRunVerificationRepository>(verifications);
            services.RemoveAll<IPlatformRunRepository>();
            services.AddSingleton<IPlatformRunRepository>(platformRuns);
            services.RemoveAll<IPlatformSettingRepository>();
            services.AddSingleton<IPlatformSettingRepository>(settings);
            services.RemoveAll<IReviewRepository>();
            services.AddSingleton(reviewPort);
            services.RemoveAll<IInventoryToolReads>();
            services.AddSingleton(toolReadPort);
            azure.Replace(services);
            unitOfWork.Wrap(services);
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);
        var unitOfWorkTouchesBefore = unitOfWork.Touches;
        var tokens = factory.Services.GetRequiredService<ScriptDownloadTokens>();
        var tokensBefore = tokens.Count;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            RunAsync(circuit.Runner, serviceType, service => awaitResult(methodInfo.Invoke(service, BindingFlags.DoNotWrapExceptions, null, arguments, null)), TestContext.CancellationToken));

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.AreEqual(0, inventory.Reads);
        Assert.AreEqual(0, inventory.Projects.Reads);
        Assert.AreEqual(0, trigger.Touches);
        Assert.AreEqual(0, directory.Calls, "The guard checks the token's roles before asking Entra ID.");
        Assert.AreEqual(0, people.Calls, "Nobody is looked up in Entra ID before the role check.");
        Assert.AreEqual(0, scopes.Calls, "No subscription or group is read from Azure before the role check.");
        Assert.AreEqual(0, names.Calls, "No name is checked in Azure before the role check.");
        Assert.AreEqual(0, previews.Calls, "No preview is read, queued or woken before the role check.");
        Assert.AreEqual(0, requestEvents.Calls, "No open request page is told to read again before the role check.");
        Assert.AreEqual(tokensBefore, tokens.Count, "No download token is issued before the role check.");
        Assert.AreEqual(0, notifications.Calls, "No notification is read, added or marked before the role check.");
        Assert.AreEqual(0, users.Listings, "No approver is looked up before the role check.");
        Assert.AreEqual(0, conversations.Calls, "No conversation is read before the role check.");
        Assert.AreEqual(0, verifications.Calls, "No verification is read or queued before the role check.");
        Assert.AreEqual(0, platformRuns.Calls, "No platform run is read or queued before the role check.");
        Assert.AreEqual(0, settings.Calls, "No setting is read or written before the role check.");
        Assert.AreEqual(0, reviews.Calls, "No submit check is read or written before the role check.");
        Assert.AreEqual(0, toolReads.Calls, "No inventory row is read for a check before the role check.");
        Assert.AreEqual(0, azure.Calls, "Azure is neither asked nor written to before the role check.");
        Assert.AreEqual(unitOfWorkTouchesBefore, unitOfWork.Touches, "Signing in saves the user; the refused call must save nothing.");
    }

    private static IEnumerable<Type> ServicesTakingTheAuthorizer() =>
        typeof(IAuthorizer).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => type.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IAuthorizer))))
            .Where(type => !JobOnlyServices.Contains(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

    private static IEnumerable<MethodInfo> PublicMethods(Type service) =>
        service.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.DeclaringType != typeof(object) && !method.IsSpecialName)
            .OrderBy(Signature, StringComparer.Ordinal);

    private static string Signature(MethodInfo method)
    {
        var typeParameters = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(TypeName))}>" : "";
        return $"{method.Name}{typeParameters}({string.Join(", ", method.GetParameters().Select(parameter => TypeName(parameter.ParameterType)))})";
    }

    private static string TypeName(Type type) =>
        type switch
        {
            { IsGenericParameter: true } => type.Name,
            { IsGenericType: true } => $"{type.Namespace}.{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>",
            _ => type.FullName ?? type.Name,
        };

    private static void AssertEveryDependencyIsCounted(Type service)
    {
        var uncounted = UncountedDependencies(service, CountedThroughTheirPorts);
        Assert.IsEmpty(uncounted, $"{service.Name} reaches {string.Join(", ", uncounted)}: add a counting fake for it to this test so a call made before the role check is caught.");
    }

    private static List<string> UncountedDependencies(Type service, HashSet<Type> countedThroughTheirPorts)
    {
        var uncounted = new List<string>();
        var visited = new HashSet<Type> { service };
        var pending = new Queue<Type>([service]);
        while (pending.TryDequeue(out var type))
        {
            foreach (var parameterType in type.GetConstructors().SelectMany(constructor => constructor.GetParameters()).Select(parameter => parameter.ParameterType))
            {
                if (countedThroughTheirPorts.Contains(parameterType))
                {
                    if (visited.Add(parameterType))
                    {
                        pending.Enqueue(parameterType);
                    }
                }
                else if (!CountedConstructorParameters.Contains(parameterType) && !AmbientConstructorParameters.Contains(parameterType))
                {
                    uncounted.Add(TypeName(parameterType));
                }
            }
        }

        return [.. uncounted.Distinct(StringComparer.Ordinal)];
    }

    // A generic method runs with bool for each type argument; SampleArguments holds its bool forms.
    private static MethodInfo Closed(MethodInfo method) =>
        method.IsGenericMethodDefinition ? method.MakeGenericMethod([.. method.GetGenericArguments().Select(_ => typeof(bool))]) : method;

    private static Func<object?, Task> AwaiterFor(MethodInfo method)
    {
        Assert.IsFalse(method.ContainsGenericParameters, $"{Signature(method)} is generic: teach this test which type arguments to call it with.");

        var returnType = method.ReturnType;
        Func<object?, Task>? awaiter = null;
        if (typeof(Task).IsAssignableFrom(returnType))
        {
            awaiter = result => (Task)result!;
        }
        else if (returnType == typeof(void) || returnType.IsPrimitive || returnType.IsEnum)
        {
            // A synchronous method's refusal is thrown by the call itself, before there is a result to await.
            awaiter = _ => Task.CompletedTask;
        }
        else if (returnType == typeof(ValueTask))
        {
            awaiter = result => ((ValueTask)result!).AsTask();
        }
        else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            var asTask = returnType.GetMethod(nameof(ValueTask<int>.AsTask))!;
            awaiter = result => (Task)asTask.Invoke(result, null)!;
        }

        Assert.IsNotNull(awaiter, $"{Signature(method)} returns {TypeName(returnType)}: this test awaits only Task and ValueTask; teach it this shape.");
        return awaiter;
    }

    private static Task RunAsync(IOperationRunner runner, Type serviceType, Func<object, Task> operation, CancellationToken cancellationToken) =>
        (Task)typeof(ServiceRoleCheckTests)
            .GetMethod(nameof(RunAsServiceAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(serviceType)
            .Invoke(null, BindingFlags.DoNotWrapExceptions, null, [runner, operation, cancellationToken], null)!;

    private static Task RunAsServiceAsync<TService>(IOperationRunner runner, Func<object, Task> operation, CancellationToken cancellationToken)
        where TService : notnull =>
        runner.RunAsync<TService>((service, _) => operation(service), cancellationToken);

    private static object[] ArgumentsFor(MethodInfo method, CancellationToken cancellationToken) =>
        [.. method.GetParameters().Select(parameter => ArgumentFor(parameter, method, cancellationToken))];

    private static object ArgumentFor(ParameterInfo parameter, MethodInfo method, CancellationToken cancellationToken)
    {
        if (parameter.ParameterType == typeof(CancellationToken))
        {
            return cancellationToken;
        }

        Assert.IsTrue(
            SampleArguments.TryGetValue(parameter.ParameterType, out var sample),
            $"{method.DeclaringType?.Name}.{method.Name} takes a {TypeName(parameter.ParameterType)}: add a valid sample to {nameof(SampleArguments)}.");
        return sample;
    }

    private sealed class CountingEntraDirectory : IEntraDirectory
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<EntraAccount?>(new EntraAccount(AccountEnabled: true, AppRoles.All));
        }
    }

    private sealed class CountingPeopleSearch : IEntraPeopleSearch
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<IReadOnlyList<EntraPerson>>([]);
        }
    }

    private sealed class CountingNameCheck : IAzureNameCheck
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(NameCheckResult.Available);
        }
    }

    private sealed class CountingScopeDirectory : IAzureScopeDirectory
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<AzureScopeList> ListAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new AzureScopeList([], [], MoreThanListed: false));
        }
    }

    // The preview table and the preview job's wake-up, counted together.
    private sealed class CountingPreviewRuns : IPreviewRunRepository, IPreviewQueueTrigger
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IPreviewRunRepository>();
            services.AddSingleton<IPreviewRunRepository>(this);
            services.RemoveAll<IPreviewQueueTrigger>();
            services.AddSingleton<IPreviewQueueTrigger>(this);
        }

        public void RequestRun() => Interlocked.Increment(ref _calls);

        public void Add(PreviewRun run) => Interlocked.Increment(ref _calls);

        public Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) => Counted<PreviewRun?>(null);

        public Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => Counted<PreviewRun?>(null);

        public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Counted<PreviewRun?>(null);

        public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) => Counted<PreviewRun?>(null);

        public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken) => Counted<PreviewRun?>(null);

        public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => Counted<DateTimeOffset?>(null);

        public Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) => Counted<IReadOnlyList<PreviewRun>>([]);

        public Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Counted(0);

        public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
            IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<TResult>>([]);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    private sealed class CountingVerifications : IRunVerificationRepository
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Add(RunVerification verification) => Interlocked.Increment(ref _calls);

        public Task<RunVerification?> GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken) => Counted<RunVerification?>(null);

        public Task<RunVerification?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Counted<RunVerification?>(null);

        public Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => Counted<RunVerification?>(null);

        public Task<RunVerification?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) => Counted<RunVerification?>(null);

        public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => Counted<DateTimeOffset?>(null);

        public Task<IReadOnlyList<RunVerification>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) => Counted<IReadOnlyList<RunVerification>>([]);

        public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<TResult>>([]);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    private sealed class CountingAzureCalls : IDeploymentExecutor, IPreviewService, IRunVerificationReader
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IDeploymentExecutor>();
            services.AddSingleton<IDeploymentExecutor>(this);
            services.RemoveAll<IPreviewService>();
            services.AddSingleton<IPreviewService>(this);
            services.RemoveAll<IRunVerificationReader>();
            services.AddSingleton<IRunVerificationReader>(this);
        }

        public Task CheckSignInAsync(CancellationToken cancellationToken) => Refuse<bool>();

        public Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken) => Refuse<bool>();

        public Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken) => Refuse<DeploymentProgress?>();

        public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken) => Refuse<PreviewResult>();

        public Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken) => Refuse<StackReading?>();

        public Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken) => Refuse<IReadOnlyList<ComparedChange>>();

        private Task<T> Refuse<T>()
        {
            Interlocked.Increment(ref _calls);
            return Task.FromException<T>(new InvalidOperationException("Azure was reached."));
        }
    }

    private sealed class CountingPlatformRuns : IPlatformRunRepository
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Add(PlatformRun run) => Interlocked.Increment(ref _calls);

        public Task<PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) => Counted<PlatformRun?>(null);

        public Task<PlatformRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Counted<PlatformRun?>(null);

        public Task<PlatformRun?> GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) => Counted<PlatformRun?>(null);

        public Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Counted(false);

        public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) => Counted<DateTimeOffset?>(null);

        public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<PlatformRun, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    private sealed class CountingSettings : IPlatformSettingRepository
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<TResult?> GetAsync<TResult>(string name, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<TResult?> GetInForceAtAsync<TResult>(string name, DateTimeOffset atUtc, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<PlatformSetting?> GetForUpdateAsync(string name, CancellationToken cancellationToken) => Counted<PlatformSetting?>(null);

        public void Add(PlatformSetting setting) => Interlocked.Increment(ref _calls);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    private sealed class CountingConversations : IConversationRepository
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<TResult?> GetOwnedByIdAsync<TResult>(int conversationId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<Guid?> FindOpenForRequestAsync(int ownerUserId, int changeRequestId, CancellationToken cancellationToken) => Counted<Guid?>(null);

        public Task<IReadOnlyList<TResult>> ListBoundToRequestAsync<TResult>(int changeRequestId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<TResult>>([]);

        public Task<IReadOnlyList<MessageLength>> ListOwnedMessageLengthsAsync(int conversationId, int ownerUserId, int afterSequence, int maxCount, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<MessageLength>>([]);

        public Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
            int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<TResult>>([]);

        public Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<int>>([]);

        public Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Counted(0);

        public void Add(Conversation conversation) => Interlocked.Increment(ref _calls);

        public void AddMessage(ConversationMessage message) => Interlocked.Increment(ref _calls);

        public void AddTurn(AgentTurn turn) => Interlocked.Increment(ref _calls);

        public Task<ConversationForSend?> GetOwnedForSendAsync(Guid publicId, int ownerUserId, CancellationToken cancellationToken) => Counted<ConversationForSend?>(null);

        public Task<SendKeyUse?> FindSendAsync(Guid messageKey, Guid turnKey, CancellationToken cancellationToken) => Counted<SendKeyUse?>(null);

        public Task<bool> HasActiveTurnAsync(Guid publicId, CancellationToken cancellationToken) => Counted(false);

        public Task<TResult?> GetLatestTurnAsync<TResult>(int conversationId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<TResult?>(default);

        public Task<bool> IsPromptVersionRetiredAsync(string promptVersion, DateTimeOffset idleSinceUtc, CancellationToken cancellationToken) => Counted(false);

        public Task<int> RequestStopAsync(int turnId, int conversationId, CancellationToken cancellationToken) => Counted(0);

        public Task<Conversation?> GetForUpdateAsync(int conversationId, CancellationToken cancellationToken) => Counted<Conversation?>(null);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    private sealed class CountingNotifications : INotificationRepository
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Add(Notification notification) => Interlocked.Increment(ref _calls);

        public Task<IReadOnlyList<TResult>> ListLatestVisibleAsync<TResult>(
            int recipientUserId, RequestScope scope, bool withApprovalItems, Expression<Func<Notification, TResult>> selector, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<TResult>>([]);

        public Task<int> CountUnreadVisibleAsync(int recipientUserId, RequestScope scope, bool withApprovalItems, int upTo, CancellationToken cancellationToken) => Counted(0);

        public Task<int> MarkReadAsync(int notificationId, int recipientUserId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) => Counted(0);

        public Task<int> MarkAllReadAsync(int recipientUserId, int upToNotificationId, DateTimeOffset readAtUtc, CancellationToken cancellationToken) => Counted(0);

        public Task<int> DeleteExpiredAsync(DateTimeOffset readBeforeUtc, DateTimeOffset createdBeforeUtc, int maxCount, CancellationToken cancellationToken) => Counted(0);

        public Task<IReadOnlyList<int>> ListRecipientsOfSourceAsync(NotificationSource sourceKind, int sourceId, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<int>>([]);

        public Task<IReadOnlyList<int>> ListRecipientsOfRequestAsync(int changeRequestId, NotificationType type, CancellationToken cancellationToken) =>
            Counted<IReadOnlyList<int>>([]);

        private Task<T> Counted<T>(T value)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(value);
        }
    }

    // The sign-in and the runner's session check read users by key; only the listing a notification needs is counted.
    private sealed class CountingUsers(IUserRepository inner) : IUserRepository
    {
        private int _listings;

        public int Listings => Volatile.Read(ref _listings);

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindByObjectIdAsync(objectId, selector, cancellationToken);

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindByIdAsync(userId, selector, cancellationToken);

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => inner.GetForUpdateAsync(userId, cancellationToken);

        public void Add(User user) => inner.Add(user);

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _listings);
            return inner.ListIdsSignedInWithAnyAsync(roles, maxCount, cancellationToken);
        }
    }

    private sealed class CountingRequestEvents : IRequestEventPublisher
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IRequestEventPublisher>();
            services.AddSingleton<IRequestEventPublisher>(this);
        }

        public void PublishPreviewFinished(int changeRequestId) => Interlocked.Increment(ref _calls);

        public void PublishVerificationChanged(int changeRequestId) => Interlocked.Increment(ref _calls);

        public void PublishRequestChanged(int changeRequestId, int version, int requesterUserId) => Interlocked.Increment(ref _calls);

        public void PublishNotificationsChanged(IReadOnlyCollection<int> recipientUserIds)
        {
            if (recipientUserIds.Count > 0)
            {
                Interlocked.Increment(ref _calls);
            }
        }
    }

    private sealed class TouchCountingSyncTrigger : IInventorySyncTrigger
    {
        private int _touches;

        public int Touches => Volatile.Read(ref _touches);

        public void RequestScan() => Interlocked.Increment(ref _touches);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IInventorySyncTrigger>();
            services.AddSingleton<IInventorySyncTrigger>(this);
        }
    }

    // Wraps the host's own unit of work: sign-in still saves its user through it.
    private sealed class TouchCountingUnitOfWork
    {
        private int _touches;

        public int Touches => Volatile.Read(ref _touches);

        public void Wrap(IServiceCollection services)
        {
            var host = services.Single(d => d.ServiceType == typeof(IUnitOfWork));
            var implementation = host.ImplementationType ?? throw new InvalidOperationException("The host's IUnitOfWork is no longer registered by type; teach this test its shape.");
            services.Remove(host);
            services.AddScoped<IUnitOfWork>(sp => new Counting((IUnitOfWork)ActivatorUtilities.CreateInstance(sp, implementation), this));
        }

        private sealed class Counting(IUnitOfWork inner, TouchCountingUnitOfWork counter) : IUnitOfWork
        {
            public Task SaveAsync(CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._touches);
                return inner.SaveAsync(cancellationToken);
            }

            public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._touches);
                return inner.ExecuteInTransactionAsync(operation, cancellationToken);
            }
        }
    }

    private sealed class ExemptedType(IInventoryReader reader)
    {
        public IInventoryReader Reader { get; } = reader;
    }

    private sealed class ServiceOverAnExemptedType(ExemptedType exempted)
    {
        public ExemptedType Exempted { get; } = exempted;
    }
}
