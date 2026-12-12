namespace ValleyServer.Standalone;

// Host requests. Built-in locations have no instance ID. Each dynamic creation gets a fresh ID.
public sealed record CreateLocation(string LocationId, int Width, int Height, WeatherRegion? Region = null);
public sealed record ActivateLocation(string LocationId, Guid? InstanceId);
public sealed record DeactivateLocation(string LocationId, Guid? InstanceId);
public sealed record RetireLocation(string LocationId, Guid InstanceId);

public sealed record LocationCreated(LocationDefinition Location) : ServerEvent;
public sealed record LocationActivated(LocationDefinition Location, string Reason) : ServerEvent;
public sealed record LocationDeactivated(LocationDefinition Location, string Reason) : ServerEvent;
public sealed record LocationRemoved(LocationDefinition Location) : ServerEvent;
