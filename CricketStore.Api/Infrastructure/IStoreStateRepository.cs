namespace CricketStore.Api.Infrastructure;

public interface IStoreStateRepository
{
    string? Load();
    void Save(string serializedState);
}
