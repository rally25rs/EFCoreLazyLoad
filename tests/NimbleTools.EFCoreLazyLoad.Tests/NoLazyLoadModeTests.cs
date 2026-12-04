using Microsoft.EntityFrameworkCore;
using NimbleTools.EFCoreLazyLoad.Tests.Data;

namespace NimbleTools.EFCoreLazyLoad.Tests;

public class NoLazyLoadModeTests(TestDatabaseFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetterReturnsCurrentValue_AndExplicitLoadingStillWorks(bool log)
    {
        await using var host = db.CreateHost(o =>
        {
            o.Mode = LazyLoadMode.NoLazyLoad;
            o.LogLazyLoads = log;
        });
        var customer = await host.Context.Customers.Include(c => c.Hobbies)
            .SingleAsync(c => c.Id == TestDatabaseFixture.CustomerWithHobbiesId, Ct);

        Assert.Empty(host.Sql.During(() =>
        {
            Assert.Equal(3, customer.Hobbies.Count);
            Assert.Null(customer.Address);
        }));

        var address = host.Context.Entry(customer).Reference(c => c.Address);
        Assert.False(address.IsLoaded);
        await address.LoadAsync(Ct);
        Assert.Empty(host.Sql.During(() => Assert.Equal("Springfield", customer.Address.City)));
        Assert.Empty(host.Logs.LazyLoadEntries);
    }

    [Fact]
    public async Task PropertyOverride_SkipsLazyLoading_InThrowMode()
    {
        await using var host = db.CreateHost(o =>
        {
            o.Mode = LazyLoadMode.Throw;
            o.LogLazyLoads = true;
        });
        var parcel = await host.Context.Set<Parcel>().AsNoTracking().FirstAsync(Ct);

        Assert.Empty(host.Sql.During(() => Assert.Null(parcel.Shipment)));
        Assert.Empty(host.Logs.LazyLoadEntries);
    }
}
