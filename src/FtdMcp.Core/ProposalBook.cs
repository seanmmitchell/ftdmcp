namespace FtdMcp.Core;

// Active host and guest limits count work awaiting a decision or verification.
// Retain a separate bounded set of terminal answers for retries and late polls.
public sealed class ProposalBook<T> where T : class
{
    private readonly Dictionary<Guid,T> active=new();
    private readonly Dictionary<Guid,T> retained=new();
    private readonly Queue<Guid> completed=new();
    // IDs outlive the heavy result objects, preventing accidental replay after eviction.
    private readonly HashSet<string> issued=new(StringComparer.Ordinal);
    public int Count=>active.Count;
    public IEnumerable<T> Values=>active.Values;
    public bool WasIssued(string id)=>issued.Contains(id);

    public void Add(Guid ticket,T value,string? guestId=null)
    {
        if (active.Count>=32 || active.ContainsKey(ticket) || retained.ContainsKey(ticket) ||
            (guestId!=null && !issued.Add(guestId)))
            throw new ArgumentException("Duplicate ticket or too many active proposals.");
        active.Add(ticket,value);
    }

    public bool TryGetValue(Guid ticket,out T value) =>
        active.TryGetValue(ticket,out value!) || retained.TryGetValue(ticket,out value!);

    public T? Find(Func<T,bool> predicate) =>
        active.Values.FirstOrDefault(predicate)??retained.Values.FirstOrDefault(predicate);

    public void Retire(Guid ticket,int limit)
    {
        if (!active.Remove(ticket,out var value)) return;
        retained.Add(ticket,value);
        completed.Enqueue(ticket);
        while (completed.Count>Math.Max(1,limit)) retained.Remove(completed.Dequeue());
    }

    public void Remove(Guid ticket)=>active.Remove(ticket);

    public void Clear()
    {
        active.Clear(); retained.Clear(); completed.Clear(); issued.Clear();
    }
}
