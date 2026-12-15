using LiteDB;

namespace CricketStore.Api.Infrastructure;

public sealed class LiteDbStoreStateRepository : IStoreStateRepository, IDisposable
{
    private readonly LiteDatabase _database;
    private readonly ILiteCollection<StoreStateDocument> _documents;

    public LiteDbStoreStateRepository(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var path = Path.GetFullPath(
            configuration["Store:DatabasePath"]
                ?? Path.Combine(environment.ContentRootPath, "App_Data", "franchise-store.db"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _database = new LiteDatabase(path);
        _documents = _database.GetCollection<StoreStateDocument>("storeState");
    }

    public string? Load() => _documents.FindById("current")?.Payload;

    public void Save(string serializedState) =>
        _documents.Upsert(new StoreStateDocument("current", serializedState));

    public void Dispose() => _database.Dispose();

    private sealed record StoreStateDocument
    {
        [BsonId]
        public string Id { get; init; } = string.Empty;
        public string Payload { get; init; } = string.Empty;

        public StoreStateDocument()
        {
        }

        public StoreStateDocument(string id, string payload)
        {
            Id = id;
            Payload = payload;
        }
    }
}
