---
name: dotnet
description: >-
  C# craft for DevopsApp: putting new code on the call path and in the layer it belongs to, async and
  cancellation, nullable reference types, sealed types and primary constructors, dependency injection
  lifetimes, options validation on start-up, exceptions and the per-host translator, source-generated
  logging, Blazor Interactive Server specifics, and the comments a change has to keep true.
when_to_use: >-
  Writing or reviewing C# or Razor code in src/, hosts/ or tests/.
paths:
  - "src/**/*.cs"
  - "src/**/*.razor"
  - "hosts/**/*.cs"
  - "tests/**/*.cs"
---

The rules are decided in `docs/17-code-architecture.md` and listed in `CLAUDE.md` ("Invariants");
conventions from Microsoft Learn, each with its link, are in `docs/20-conventions-from-learn.md` §5. This
skill is how to apply them; it does not restate them. When Learn and memory disagree, Learn wins: check
it (Microsoft Learn MCP) and cite the link.

### Call path and layering

```text
Page (Web.UI, ViewModels) -> Application service (DTOs, ports) -> repository interface (Domain) -> repository (Persistence)
                                                             \-> port -> adapter (Infrastructure.Azure / Infrastructure.Claude)
```

The innermost layer is **Domain** (entities, value objects, domain errors, repository interfaces,
`IUnitOfWork`). Each host's `Program.cs` is the only composition root. Pages call Application services
in-process through the per-operation runner: there is no REST API, no controller and no JWT between
Blazor and the backend; sign-in is Microsoft Entra ID.

Put new code on this path. Do not introduce a pattern the project does not use: a mediator, a handler per
request, a generic repository, AutoMapper, or an abstraction with no real second implementation is a
design decision the change was not asked to make. Prefer explicit operations (`ApproveAsync`,
`AddVersionAsync`) over CRUD shapes. Domain rules live in entity methods, not services.

### Language and style

Match the surrounding file first; the build enforces code style and treats warnings as errors.

- Respect nullable reference types. Do not silence a warning with `!` when the null case is real; use
  `required` members instead of `= null!`.
- `sealed` unless something derives from it. Primary constructors for DI.
- `Async` suffix; `CancellationToken` last and passed to everything that takes one.
- Never `.Result`, `.Wait()`, `GetAwaiter().GetResult()` or `async void`. The deadlock looks like a hang
  with no error at all. Never `ConfigureAwait(false)` in Razor components.
- Time comes from an injected `TimeProvider` as `DateTimeOffset` in UTC; never `DateTime.Now` or
  `DateTime.UtcNow`.
- IDs are plain `int` with descriptive parameter names (`changeRequestId`, never `id`), and named
  arguments where two IDs travel together.
- Validate arguments before the first `await`.

### Dependency injection, options, errors

See `references/dependency-injection.md` when a lifetime is chosen, a background service takes a
dependency, options are bound, or a Blazor component needs a service.

Errors are exceptions, not `Result<T>`: a `DomainException` with a stable `Code` and kind, turned into a
UI message by one translator per host. Never throw `Exception` itself, never catch it outside a top-level
handler, never swallow one silently. Validation is an explicit Application validator per command
returning every field error (no FluentValidation); DataAnnotations only on ViewModels, for the form.
Bind forms to classes with settable properties; if an attribute sits on a positional record parameter,
check which validator actually reads it and cover it with a test.

### Results, size and interfaces

The rules are CLAUDE.md invariants 16 to 19, detailed in docs/17 "Honest results, size and interfaces".
Craft for meeting them:

- Give a result type a state for "could not check" with its code, instead of a boolean that only says
  found or not found. Callers then cannot turn an incomplete check into a clean or a wrong refusal.
- Let the caller's or the host's cancellation propagate and leave the work resumable; catch only the
  platform's own deadline token (a linked `CancellationTokenSource` you created), filtered with
  `when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)` as
  `PreviewWorker` does, so a cancellation from anywhere else is never taken for a timeout.
- Split a large class along a seam that already has its own state or loop (a timer follower, a dialog
  flow, a walk over one input). When several services take the same cross-cutting ports, that group is
  the seam.
- Write the interface and its test fake in the same change.

### Logging

See `references/logging.md` whenever a log line is added or changed.

### Comments

Comment only where the code alone would mislead: a hidden constraint, a workaround, a security or
fail-closed choice, something that looks wrong on purpose, a non-Scoped lifetime. One or two lines, the
*why* only. Cite a doc or a Learn link for an owner decision or a Microsoft rule; otherwise the commit
carries it. Never delete a comment that records a real incident, and fix any comment a change makes untrue.

```csharp
// Good: says what the code cannot.
// Azure resource IDs ignore case; a culture-aware compare could match two different IDs.
if (resourceId.StartsWith(scopePrefix, StringComparison.OrdinalIgnoreCase))

// Bad: restates the code and narrates its history.
// Check whether the resource ID starts with the scope. This check was added after a review found
// that IDs were not being compared correctly, which meant that ...
if (resourceId.StartsWith(scopePrefix, StringComparison.OrdinalIgnoreCase))
```

### When not to use this skill

EF Core modelling and queries are the `ef-core` skill; test structure is `testing`; Razor component
authoring, forms and prerendering are the `dotnet-blazor` plugin skills. The SQL a query produces is not
reasoned about from here.
