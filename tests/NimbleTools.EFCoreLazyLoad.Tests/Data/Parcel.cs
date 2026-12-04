namespace NimbleTools.EFCoreLazyLoad.Tests.Data;

[LazyLoad]
public partial class Parcel
{
    public int Id { get; set; }
    public int ShipmentId { get; set; }
    public double WeightKg { get; set; }

    [LazyLoad(Mode = LazyLoadMode.NoLazyLoad)]
    public partial Shipment Shipment { get; set; }
}
