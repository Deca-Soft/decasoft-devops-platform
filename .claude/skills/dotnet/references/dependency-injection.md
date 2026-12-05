### Dependency injection and options

The decided rules are `docs/17-code-architecture.md` "Dependency injection" and `docs/20-conventions-from-learn.md` §5.
Applying them:

- Register through the layer's extension (`AddApplication()`, `AddPersistence(...)`,
  `AddAzureAdapters(...)`), explicitly, one line per service. No assembly scanning.
- Scoped by default. A Singleton or Transient carries a one-line comment saying why (costly or shared
  thread-safe state, `TimeProvider.System`, Azure SDK clients). A Singleton never takes a Scoped
  dependency; `ValidateScopes` and `ValidateOnBuild` catch it at start, but they do not catch an optional
  parameter that resolves to null or an `@inject` in a component, so security ports are never optional.
- Constructor injection only: no `IServiceProvider` in services, no `BuildServiceProvider` during
  registration, DI factories fast and synchronous.
- Blazor Interactive Server: a Scoped service lives for the whole circuit. Components never hold a
  `DbContext`; each operation runs in its own scope through the per-operation runner, which copies the
  circuit user into `ICurrentUser`. Only the runner and the background job worker use
  `IServiceScopeFactory`. No user state in Singletons; a loading flag stops overlapping operations.
- A background service creates a scope per unit of work and never captures a Scoped service.
- Options: `AddOptionsWithValidateOnStart<T>().Bind(...)` with annotations or `[OptionsValidator]`;
  cross-field rules in `IValidateOptions<T>`. A misconfigured host refuses to start.
- HTTP: Azure SDK clients are Singletons outside `IHttpClientFactory`; other HTTP goes through typed
  clients injected into Scoped services. No extra retry layer on top of the SDK or the resilience handler.
