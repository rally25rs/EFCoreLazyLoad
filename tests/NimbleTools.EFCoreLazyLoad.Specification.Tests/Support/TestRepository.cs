using Ardalis.Specification;
using Ardalis.Specification.EntityFrameworkCore;
using NimbleTools.EFCoreLazyLoad.Tests.Data;

namespace NimbleTools.EFCoreLazyLoad.Specification.Tests.Support;

/// <summary>The usual Ardalis.Specification repository: a <see cref="RepositoryBase{T}" /> over the app's context.</summary>
public sealed class TestRepository<T>(TestDbContext context) : RepositoryBase<T>(context), IReadRepositoryBase<T>
    where T : class;
