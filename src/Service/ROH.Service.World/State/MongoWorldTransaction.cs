using System.Linq.Expressions;
using MongoDB.Driver;

namespace ROH.Service.World.State;

internal interface ITransactionalStore<TStore>
{
    bool UseTransactions { get; }
    Task<TResult> RunAsync<TResult>(Func<TStore, CancellationToken, Task<TResult>> operation, CancellationToken token);
}

internal static class MongoWorldTransaction
{
    public static async Task<TResult> RunAsync<TResult>(IMongoClient client,
        Func<IClientSessionHandle, CancellationToken, Task<TResult>> operation, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var session = await client.StartSessionAsync(cancellationToken: deadline.Token).ConfigureAwait(false);
        var options = new TransactionOptions(readConcern: ReadConcern.Snapshot,
            readPreference: ReadPreference.Primary, writeConcern: WriteConcern.WMajority);

        // WithTransaction retries transient conflicts. A concurrent first insert
        // can instead report a duplicate key. Re-read once in a new snapshot
        // so the domain can return its normal replay or conflict result.
        try
        {
            return await session.WithTransactionAsync(operation, options, deadline.Token).ConfigureAwait(false);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await session.WithTransactionAsync(operation, options, deadline.Token).ConfigureAwait(false);
        }
    }
}

// A scoped store binds every read and write to the same session. Standalone
// callers use ordinary driver overloads. No session is shared between requests.
internal sealed class MongoWorldCollection<T>(IMongoCollection<T> collection, IClientSessionHandle? session)
{
    public IFindFluent<T, T> Find(Expression<Func<T, bool>> predicate) =>
        Find(Builders<T>.Filter.Where(predicate));

    public IFindFluent<T, T> Find(FilterDefinition<T> filter) =>
        session is null ? collection.Find(filter) : collection.Find(session, filter);

    public Task InsertOneAsync(T document, CancellationToken cancellationToken) =>
        session is null
            ? collection.InsertOneAsync(document, cancellationToken: cancellationToken)
            : collection.InsertOneAsync(session, document, cancellationToken: cancellationToken);

    public Task<ReplaceOneResult> ReplaceOneAsync(Expression<Func<T, bool>> predicate, T document,
        ReplaceOptions options, CancellationToken token) =>
        session is null
            ? collection.ReplaceOneAsync(predicate, document, options, token)
            : collection.ReplaceOneAsync(session, predicate, document, options, token);

    public Task<UpdateResult> UpdateOneAsync(Expression<Func<T, bool>> predicate, UpdateDefinition<T> update,
        CancellationToken cancellationToken) =>
        UpdateOneAsync(Builders<T>.Filter.Where(predicate), update, cancellationToken);

    public Task<UpdateResult> UpdateOneAsync(FilterDefinition<T> filter, UpdateDefinition<T> update,
        CancellationToken cancellationToken) =>
        session is null
            ? collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken)
            : collection.UpdateOneAsync(session, filter, update, cancellationToken: cancellationToken);
}
