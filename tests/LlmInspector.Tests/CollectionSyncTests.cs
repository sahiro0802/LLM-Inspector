using System.Collections.ObjectModel;
using System.Collections.Specialized;
using LlmInspector.Core.Collections;
using Xunit;

namespace LlmInspector.Tests;

public sealed class CollectionSyncTests
{
    private sealed class Row(string key, int value)
    {
        public string Key { get; } = key;
        public int Value { get; set; } = value;
    }

    private static void Sync(ObservableCollection<Row> target, params Row[] incoming) =>
        CollectionSync.ByKey(target, incoming, r => r.Key, (old, next) => old.Value = next.Value);

    [Fact]
    public void UnchangedKeysKeepIdentityAndDoNotResetOrReplace()
    {
        var a = new Row("a", 1);
        var b = new Row("b", 2);
        var rows = new ObservableCollection<Row> { a, b };
        int changes = 0;
        rows.CollectionChanged += (_, _) => changes++;
        Sync(rows, new("a", 10), new("b", 20));
        Assert.Same(a, rows[0]);
        Assert.Same(b, rows[1]);
        Assert.Equal(10, a.Value);
        Assert.Equal(20, b.Value);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void ReorderAddAndRemoveRetainMatchingObjects()
    {
        var a = new Row("a", 1);
        var b = new Row("b", 2);
        var rows = new ObservableCollection<Row> { a, b, new("old", 0) };
        var actions = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => actions.Add(e.Action);
        var c = new Row("c", 3);
        Sync(rows, new("b", 22), c, new("a", 11));
        Assert.Equal(new[] { "b", "c", "a" }, rows.Select(r => r.Key));
        Assert.Same(b, rows[0]);
        Assert.Same(c, rows[1]);
        Assert.Same(a, rows[2]);
        Assert.Equal(22, b.Value);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Replace, actions);
        Sync(rows);
        Assert.Empty(rows);
    }

    [Fact]
    public void DuplicateKeysAreMatchedIndividually()
    {
        var a = new Row("same", 1);
        var b = new Row("same", 2);
        var rows = new ObservableCollection<Row> { a, b };
        Sync(rows, new("same", 10), new("same", 20), new("same", 30));
        Assert.Equal(3, rows.Count);
        Assert.Same(a, rows[0]);
        Assert.Same(b, rows[1]);
        Assert.Equal(new[] { 10, 20, 30 }, rows.Select(r => r.Value));
    }

    [Fact]
    public void PositionalLabelsOnlyNotifyForChanges()
    {
        var labels = new ObservableCollection<string> { "a", "b", "c" };
        var actions = new List<NotifyCollectionChangedAction>();
        labels.CollectionChanged += (_, e) => actions.Add(e.Action);
        CollectionSync.ByIndex(labels, new[] { "a", "B" });
        Assert.Equal(new[] { "a", "B" }, labels);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Replace, NotifyCollectionChangedAction.Remove }, actions);
        actions.Clear();
        CollectionSync.ByIndex(labels, new[] { "a", "B" });
        Assert.Empty(actions);
        CollectionSync.ByIndex(labels, new[] { "a", "B", "c" });
        Assert.Equal(new[] { NotifyCollectionChangedAction.Add }, actions);
    }
}
