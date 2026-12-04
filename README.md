# NimbleTools.EFCoreLazyLoad

An extension for Entity Framework Core that lets you **optionally lazy-load entity relations**, and helps you **find places where a relation was accessed without being loaded**.

## Why

EF Core leaves a navigation property as `null` unless you explicitly load it with `Include`. Your entity classes usually declare those navigations as non-nullable (`public Address Address { get; set; }`), so the compiler and IntelliSense assume they always have a value. Forget an `Include` and you get a `NullReferenceException` at runtime, often far away from the query that caused it.

Choose how a navigation behaves when you read it:

- **Lazy-load mode**: an unloaded navigation is loaded from the database the first time you read it, so it is never unexpectedly `null`.
- **Throw mode**: reading an unloaded navigation throws a clear `NavigationNotLoadedException` that names the entity and navigation, instead of returning `null`.
- **NoLazyLoad mode**: reading a navigation returns its current value, which may be `null` even if declared non-nullable. `.Include()`, explicit loading, and EF's relationship fixup still populate the navigation normally.
- **Logging**: optionally log every time a navigation had to be lazy-loaded (or was blocked), so you can track down and add the missing `Include`s.

## Requirements

- .NET 10 (C# 14)
- Entity Framework Core 10 (any 10.x version, from 10.0.0)

## Getting started

### 1. Install the package

```shell
dotnet add package NimbleTools.EFCoreLazyLoad
```

The package is published to GitHub Packages. Add the feed once, with a personal access token that has the `read:packages` scope:

```shell
dotnet nuget add source https://nuget.pkg.github.com/nimbletools/index.json --name github --username <github user> --password <token>
```

If your repository uses [package source mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping), map the package to that feed in your `nuget.config`:

```xml
<packageSourceMapping>
  <packageSource key="github">
    <package pattern="NimbleTools.EFCoreLazyLoad" />
  </packageSource>
  <!-- your existing nuget.org mapping -->
</packageSourceMapping>
```

### 2. Mark your entities

Add `[LazyLoad]` to the entity class, make the class `partial`, and declare its navigation properties as `partial` without a body. The package implements them for you.

```csharp
using NimbleTools.EFCoreLazyLoad;

[LazyLoad]
public partial class Customer
{
    public int Id { get; set; }
    public required string Name { get; set; }

    public partial Address Address { get; set; }        // one-to-one
    public partial List<Hobby> Hobbies { get; set; }    // one-to-many
}

[LazyLoad]
public partial class Hobby
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public required string Name { get; set; }

    public partial Customer Customer { get; set; }
}
```

Regular properties in the class are left alone. To opt in only some navigations, put `[LazyLoad]` on those properties instead of on the class (the class must still be `partial`).

You can also override the context's settings for a single entity or navigation. See [Per-entity settings](#per-entity-settings).

#### Base classes

`[LazyLoad]` works on base classes, including abstract ones. Each entity needs exactly one `ILazyLoader` member for its whole inheritance hierarchy. The package adds it to the topmost `[LazyLoad]` class, and derived classes reuse it, even ones in other projects:

```csharp
[LazyLoad]
public abstract partial class EntityBase
{
    public int Id { get; set; }
}

[LazyLoad]
public partial class Customer : EntityBase
{
    public partial Address Address { get; set; }
}
```

If your entity (or one of its base classes) already declares an `ILazyLoader` field or property, as with EF Core's [lazy loading without proxies](https://learn.microsoft.com/en-us/ef/core/querying/related-data/lazy#lazy-loading-without-proxies), the package uses that member instead of adding one. It must be accessible from derived classes (`protected` or wider).

#### Read-only collections (DDD style)

If your entities keep a collection in a private field and expose it read-only, declare the navigation as a get-only `partial` property next to the field:

```csharp
[LazyLoad]
public partial class Customer
{
    private readonly List<Address> _addresses = [];

    public int Id { get; set; }

    public partial IEnumerable<Address> Addresses { get; }

    public void AddAddress(Address address)
    {
        if (Addresses.Any(a => a.Street == address.Street)) // reads through the property, so existing addresses are loaded first
        {
            throw new InvalidOperationException("Duplicate address.");
        }

        _addresses.Add(address);
    }
}
```

The package finds the field by EF Core's backing-field naming convention (`_addresses`, `_Addresses`, `m_addresses`, `m_Addresses` or `addresses`). Accessing `Addresses` loads the collection into that field, then returns it. When the field is a `List<T>` and the property is a read-only type such as `IEnumerable<T>`, `IReadOnlyCollection<T>` or `IReadOnlyList<T>`, the property returns `_addresses.AsReadOnly()`, so callers can't cast it back to the list and change it.

You can also map the field explicitly in `OnModelCreating`. Once EF knows the relationship, use `Navigation` rather than `Property`: `Addresses` is a collection of related entities.

```csharp
modelBuilder.Entity<Customer>()
    .Navigation(c => c.Addresses)
    .HasField("_addresses");
```

Put `[LazyLoad]` on the `partial` class (as above), or on the get-only `partial` property to opt in just that navigation. The field stays an ordinary, unannotated field. `HasField` tells EF where to put the rows; it doesn't change which field the generated getter reads. For a field outside the naming convention, map it with `HasField` and [call the loader from a custom getter](#collections-with-a-custom-getter).

The field can be nullable (`private List<Address>? _addresses;`). EF Core creates the list when it loads the collection, so the property returns an empty collection, not `null`, when there are no rows.

Code inside the entity that uses the field directly (`_addresses.Count`, `_addresses.Contains(...)`) does **not** trigger a lazy load, and sees an empty list if the collection wasn't loaded. Read through the property, as `AddAddress` does above, whenever the result depends on what's already in the database.

A property written by hand, such as `public IEnumerable<Address> Addresses => _addresses.AsReadOnly();`, is never lazy-loaded, and in `Throw` mode it doesn't throw either: it returns the empty list. The package reports warning EFLL010 for such properties in a `[LazyLoad]` class.

#### Collections with a custom getter

Some getters can't be generated, for example one that copies the list under a lock. Write the getter yourself, and have it ask the entity's `ILazyLoader` to load the navigation before reading the field. Declare the `ILazyLoader` member yourself (see [Base classes](#base-classes)) so your code can call it:

```csharp
[LazyLoad]
public partial class Opportunity
{
    private readonly Lock _sync = new();
    private readonly List<Quote> _quotes = [];

    [JsonIgnore]
    protected ILazyLoader? LazyLoader { get; set; }

    public IReadOnlyList<Quote> Quotes
    {
        get
        {
            lock (_sync)
            {
                LazyLoader?.Load(this, nameof(Quotes));
                return _quotes.ToList().AsReadOnly();
            }
        }
    }
}
```

The call follows the context's settings like a generated getter does: it loads, logs, or throws `NavigationNotLoadedException` in `Throw` mode. EFLL010 isn't reported for a getter that calls the loader.

To silence EFLL010 for a property that really shouldn't be lazy-loaded, use `#pragma warning disable EFLL010` around it, or set `dotnet_diagnostic.EFLL010.severity` in your `.editorconfig`.

### 3. Enable it on your DbContext

```csharp
using NimbleTools.EFCoreLazyLoad;

builder.Services.AddDbContext<AppDbContext>(options => options
    .UseSqlServer(connectionString)
    .UseLazyLoad(lazy =>
    {
        lazy.Mode = LazyLoadMode.Load;
        lazy.LogLazyLoads = true;
    }));
```

It also works with `AddDbContextPool` and with contexts you configure in `OnConfiguring`.

If some code builds the options itself and creates the context with `new` (some messaging and job frameworks do), pass your service provider: `UseLazyLoad(serviceProvider)`. It picks up options registered with [`AddEFCoreLazyLoad`](#configuring-through-dependency-injection) and logs to the application's `ILoggerFactory`, which EF Core can't find on its own for such contexts:

```csharp
var options = new DbContextOptionsBuilder<AppDbContext>()
    .UseNpgsql(connectionString)
    .UseLazyLoad(serviceProvider)
    .Options;

using var db = new AppDbContext(options);
```

### 4. Use your entities

```csharp
var customer = await db.Customers.SingleAsync(c => c.Id == id); // no Include

var city = customer.Address.City; // Load mode: Address is loaded here, not null
```

## Configuration

| Option | Default | Description |
|---|---|---|
| `Mode` | `LazyLoadMode.Load` | `Load`: query on first access. `Throw`: throw `NavigationNotLoadedException` on an unloaded navigation. `NoLazyLoad`: return the current value without querying or logging. |
| `LogLazyLoads` | `false` | Log a message each time a navigation is lazy-loaded (or blocked in `Throw` mode). |
| `LogLevel` | `LogLevel.Warning` | The level those messages are logged at. |
| `LogStackTrace` | `true` | Attach the call stack of the code that read the navigation to each message, so you can find where the lazy load came from. See [Logging](#logging). |
| `LoggerFactory` | `null` | The logger factory to write to. When not set, the application's `ILoggerFactory` is used: the one from the service provider passed to `UseLazyLoad(serviceProvider)`, or otherwise the one EF Core uses for the context (your service collection's, when you use `AddDbContext`). |

### Configuring through dependency injection

You can register the options once in your service collection, and apply them to one or more contexts:

```csharp
builder.Services.AddEFCoreLazyLoad(lazy =>
{
    lazy.Mode = builder.Environment.IsDevelopment() ? LazyLoadMode.Throw : LazyLoadMode.Load;
    lazy.LogLazyLoads = true;
});

builder.Services.AddDbContext<AppDbContext>((serviceProvider, options) => options
    .UseSqlServer(connectionString)
    .UseLazyLoad(serviceProvider));
```

A common setup is `Throw` in development and tests, so missing `Include`s fail fast, and `Load` with logging in production, so users never see an error while you collect the missing `Include`s from your logs.

### Per-entity settings

`[LazyLoad]` accepts the `Mode`, `LogLazyLoads`, `LogLevel` and `LogStackTrace` settings, which override the context's configuration for that entity or navigation:

```csharp
// Orders must always be queried with their lines: never lazy-load them, even in Load mode.
[LazyLoad(Mode = LazyLoadMode.Throw)]
public partial class Order
{
    public int Id { get; set; }
    public partial List<OrderLine> Lines { get; set; }

    // ...except the customer, which may be lazy-loaded, and is logged so the missing Include can be found.
    [LazyLoad(Mode = LazyLoadMode.Load, LogLazyLoads = true)]
    public partial Customer Customer { get; set; }
}
```

- Only the settings you set are overridden. Anything you leave out follows the context's configuration. For example, `[LazyLoad(LogLazyLoads = true)]` logs that entity's lazy loads but keeps the context's `Mode`.
- Each setting is decided separately. A setting on the navigation property wins over one on the class, and a setting on a class wins over one on its base classes, which wins over the context's configuration.
- Settings on a base class apply to derived entity classes too, unless the derived class overrides them.
- Per-entity settings are only applied when the context uses `UseLazyLoad`. `LoggerFactory` can only be set on the context.

### Logging

Messages are written under the logger category `NimbleTools.EFCoreLazyLoad`:

| Event ID | Name | When |
|---|---|---|
| 1 | `LazyLoad` | A navigation was lazy-loaded (`Load` mode). |
| 2 | `LazyLoadBlocked` | A lazy load was blocked and an exception thrown (`Throw` mode). |

Each message names the entity type and navigation, for example `Lazy-loading navigation 'Customer.Address'`, so you know which `Include` to add.

#### Finding where a lazy load came from

With `LogStackTrace` on (the default), each message also carries the call stack of the code that read the navigation. It is attached as the log entry's exception, a `LazyLoadStackTrace`, so your log provider shows it the same way it shows any exception:

```
warn: NimbleTools.EFCoreLazyLoad[1] Lazy-loading navigation 'OrderLine.Product'. Consider loading it up front with .Include() in the query that loaded the entity.
      NimbleTools.EFCoreLazyLoad.LazyLoadStackTrace: The navigation 'OrderLine.Product' was accessed from:
         at Shop.OrderLine.get_Product() in OrderLine.LazyLoad.g.cs:line 21
         at Shop.InvoiceService.Render(Order order) in InvoiceService.cs:line 42
         ...
```

- The stack trace starts at the navigation property, followed by your code that read it. EF Core's and this package's internals are left out.
- File names and line numbers appear when your app's debugging symbols (`.pdb` files) are deployed, which is the default for both Debug and Release builds.
- `LazyLoadStackTrace` is never thrown; it only carries the stack trace. Its `EntityType` and `NavigationName` properties identify the navigation. If your monitoring treats every logged exception as an error, set `LogStackTrace = false` for the context, or per entity with `[LazyLoad(LogStackTrace = false)]`.
- The stack trace is only captured when the message will actually be written (logging enabled at that level).

If you create your `DbContext` with `new` rather than through dependency injection, use `UseLazyLoad(serviceProvider)`, set `LoggerFactory`, or call EF Core's `UseLoggerFactory`, so the messages have somewhere to go.

## Using with Ardalis.Specification

The package works with [Ardalis.Specification](https://specification.ardalis.com/) (`Ardalis.Specification` and `Ardalis.Specification.EntityFrameworkCore`, version 9.x, which runs on EF Core 10). Nothing about your specifications or repositories changes: enable `UseLazyLoad` on the context, and every entity a specification returns gets lazy loading, `Throw` mode and logging.

```csharp
builder.Services.AddDbContext<AppDbContext>(options => options
    .UseSqlServer(connectionString)
    .UseLazyLoad(lazy =>
    {
        lazy.Mode = LazyLoadMode.Load;
        lazy.LogLazyLoads = true;
    }));

builder.Services.AddScoped(typeof(IReadRepositoryBase<>), typeof(Repository<>));
builder.Services.AddScoped(typeof(IRepositoryBase<>), typeof(Repository<>));

public class Repository<T>(AppDbContext db) : RepositoryBase<T>(db), IRepositoryBase<T>
    where T : class;
```

A specification's `Include` and `ThenInclude` work as usual. When a specification forgets one, reading that navigation follows the context's mode:

```csharp
public sealed class OrderWithLinesSpec : SingleResultSpecification<Order>
{
    public OrderWithLinesSpec(int id)
        => Query
            .Where(o => o.Id == id)
            .Include(o => o.Lines);   // no .ThenInclude(l => l.Product)
}

var order = await repository.SingleOrDefaultAsync(new OrderWithLinesSpec(id));

var lines = order!.Lines;           // included: returned as-is, no query
var name = lines[0].Product.Name;   // Load mode: loaded now, and logged as 'OrderLine.Product'
                                    // Throw mode: throws NavigationNotLoadedException
```

- **Find the missing Includes.** With `LogLazyLoads` on, each lazy load is logged with the entity and navigation it loaded, so you know which specification needs an `Include` or `ThenInclude`. In `Throw` mode, the exception names it too. A specification that returns a list and is missing an `Include` lazy-loads once per entity, so the log shows one message per entity.
- **No-tracking specifications** (`Query.AsNoTracking()` and `Query.AsNoTrackingWithIdentityResolution()`) behave the same way.
- **Projections** (`Specification<T, TResult>` with `Query.Select(...)`) need no `Include`s. Navigations you read inside `Select` are part of the query, so nothing is lazy-loaded or blocked. If a projection returns entities (for example `Select(o => o.Customer)`), those entities lazy-load or throw like any other.
- **Per-entity settings** from `[LazyLoad(...)]` apply to entities returned by specifications, too.
- **`WithSpecification`** on a `DbSet` or `IQueryable` behaves the same as the repository methods.

## Adding the package to an existing codebase

- **Regenerate compiled models.** If you use an EF Core [compiled model](https://learn.microsoft.com/en-us/ef/core/performance/advanced-performance-topics#compiled-models) (`dotnet ef dbcontext optimize`), regenerate it after marking your entities. The package adds an `ILazyLoader` member to each entity, which the model must include.
- **No migration is needed.** The added members aren't mapped to columns, so the database schema doesn't change.
- **Read collections through the property inside the entity.** Domain methods that read the backing field directly (`_lines.Count`, `_lines.Any(...)`) don't trigger a lazy load. Read through the property when the result depends on rows already in the database. See [Read-only collections](#read-only-collections-ddd-style).
- **Use the warnings to find what's left.** EFLL010 points at hand-written read-only collections in `[LazyLoad]` classes. Running your tests in `Throw` mode shows every navigation that is still read without being loaded.
- **XML documentation** is generated for the added member, so projects with `GenerateDocumentationFile` and warnings as errors keep building.

## Behavior notes

- **Lazy loading is synchronous.** Reading a navigation property that needs loading runs a blocking database query. This is the same as EF Core's own built-in [lazy loading](https://learn.microsoft.com/en-us/ef/core/querying/related-data/lazy), which this package builds on. Property getters can't be awaited, so neither implementation can load asynchronously. It keeps your code simple, but loading inside a loop issues one query per item (the "N+1" problem), which Microsoft warns about in [Beware of lazy loading](https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying#beware-of-lazy-loading). Use the log messages to find these spots and replace them with `Include`.
- **Loaded navigations are never re-queried.** Navigations loaded with `Include`, loaded explicitly, or already lazy-loaded are returned directly.
- **Empty collections** are loaded as an empty list, not `null`.
- **No-tracking queries** (`AsNoTracking`, `AsNoTrackingWithIdentityResolution`) are supported.
- **The context must still be alive.** Reading an unloaded navigation after its `DbContext` was disposed (or returned to the pool) throws EF Core's standard `InvalidOperationException`.
- **Turning it off temporarily:** setting `context.ChangeTracker.LazyLoadingEnabled = false` disables lazy loading and `Throw` mode for that context. Unloaded navigations then return `null`.
- **Without `UseLazyLoad`**, entities marked with `[LazyLoad]` fall back to EF Core's built-in lazy loading: they lazy-load, but you get no `Throw` mode and none of this package's logging.
- **Serialization:** the lazy-loading plumbing added to your entities is ignored by `System.Text.Json`. Serializing an entity reads its navigations, which lazy-loads them (or throws in `Throw` mode), so consider serializing DTOs rather than entities.

## Compiler diagnostics

The package reports build errors when an entity is not set up correctly:

| ID | Problem |
|---|---|
| EFLL001 | A `[LazyLoad]` class (or a class containing it) is not `partial`. |
| EFLL002 | A `[LazyLoad]` property is not `partial`, or is not a declaration without a body. |
| EFLL003 | A `[LazyLoad]` property already has an implementation. |
| EFLL004 | A `[LazyLoad]` property is a value type. Only navigations to entities and collections can be lazy-loaded. |
| EFLL005 | A `[LazyLoad]` property has no getter. |
| EFLL006 | A `[LazyLoad]` property is static or an indexer. |
| EFLL007 | A base class has a lazy-loader member that is not accessible from the derived class. |
| EFLL008 | The project's C# language version is older than 14. |
| EFLL009 | A get-only `partial` navigation's backing field has a type that can't be returned as the property's type. |
| EFLL010 | Warning: a `[LazyLoad]` class has a non-`partial`, get-only collection property over a backing field, so it will never be lazy-loaded. Make it `partial` with only `get;`, or [call the loader from your getter](#collections-with-a-custom-getter). Can be suppressed with `#pragma warning disable EFLL010`. |
