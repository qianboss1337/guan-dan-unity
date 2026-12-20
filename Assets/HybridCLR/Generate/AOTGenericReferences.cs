using System.Collections.Generic;
public class AOTGenericReferences : UnityEngine.MonoBehaviour
{

    // {{ AOT assemblies
    public static readonly IReadOnlyList<string> PatchedAOTAssemblyList = new List<string>
    {
        "System.Core.dll",
        "System.dll",
        "UnityEngine.CoreModule.dll",
        "UnityEngine.JSONSerializeModule.dll",
        "mscorlib.dll",
    };
    // }}

    // {{ constraint implement type
    // }} 

    // {{ AOT generic types
    // System.Action<GuandanLan.OnlineRoomInfo>
    // System.Action<Main.LogEv>
    // System.Action<Main.Spike>
    // System.Action<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Action<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Action<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Action<UnityEngine.EventSystems.RaycastResult>
    // System.Action<UnityEngine.Vector2>
    // System.Action<byte>
    // System.Action<double>
    // System.Action<float>
    // System.Action<int>
    // System.Action<object,object>
    // System.Action<object>
    // System.ArraySegment.Enumerator<byte>
    // System.ArraySegment<byte>
    // System.ByReference<ushort>
    // System.Collections.Concurrent.ConcurrentQueue.<Enumerate>d__28<object>
    // System.Collections.Concurrent.ConcurrentQueue.Segment<object>
    // System.Collections.Concurrent.ConcurrentQueue<object>
    // System.Collections.Generic.ArraySortHelper<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.ArraySortHelper<Main.LogEv>
    // System.Collections.Generic.ArraySortHelper<Main.Spike>
    // System.Collections.Generic.ArraySortHelper<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.ArraySortHelper<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.ArraySortHelper<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.ArraySortHelper<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.ArraySortHelper<UnityEngine.Vector2>
    // System.Collections.Generic.ArraySortHelper<byte>
    // System.Collections.Generic.ArraySortHelper<double>
    // System.Collections.Generic.ArraySortHelper<float>
    // System.Collections.Generic.ArraySortHelper<int>
    // System.Collections.Generic.ArraySortHelper<object>
    // System.Collections.Generic.Comparer<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.Comparer<Main.LogEv>
    // System.Collections.Generic.Comparer<Main.Spike>
    // System.Collections.Generic.Comparer<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.Comparer<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.Comparer<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.Comparer<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.Comparer<UnityEngine.Vector2>
    // System.Collections.Generic.Comparer<byte>
    // System.Collections.Generic.Comparer<double>
    // System.Collections.Generic.Comparer<float>
    // System.Collections.Generic.Comparer<int>
    // System.Collections.Generic.Comparer<object>
    // System.Collections.Generic.Dictionary.Enumerator<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary.Enumerator<int,byte>
    // System.Collections.Generic.Dictionary.Enumerator<int,int>
    // System.Collections.Generic.Dictionary.Enumerator<int,object>
    // System.Collections.Generic.Dictionary.Enumerator<object,double>
    // System.Collections.Generic.Dictionary.Enumerator<object,int>
    // System.Collections.Generic.Dictionary.Enumerator<object,long>
    // System.Collections.Generic.Dictionary.Enumerator<object,object>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<int,byte>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<int,int>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<int,object>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<object,double>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<object,int>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<object,long>
    // System.Collections.Generic.Dictionary.KeyCollection.Enumerator<object,object>
    // System.Collections.Generic.Dictionary.KeyCollection<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary.KeyCollection<int,byte>
    // System.Collections.Generic.Dictionary.KeyCollection<int,int>
    // System.Collections.Generic.Dictionary.KeyCollection<int,object>
    // System.Collections.Generic.Dictionary.KeyCollection<object,double>
    // System.Collections.Generic.Dictionary.KeyCollection<object,int>
    // System.Collections.Generic.Dictionary.KeyCollection<object,long>
    // System.Collections.Generic.Dictionary.KeyCollection<object,object>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<int,byte>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<int,int>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<int,object>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<object,double>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<object,int>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<object,long>
    // System.Collections.Generic.Dictionary.ValueCollection.Enumerator<object,object>
    // System.Collections.Generic.Dictionary.ValueCollection<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary.ValueCollection<int,byte>
    // System.Collections.Generic.Dictionary.ValueCollection<int,int>
    // System.Collections.Generic.Dictionary.ValueCollection<int,object>
    // System.Collections.Generic.Dictionary.ValueCollection<object,double>
    // System.Collections.Generic.Dictionary.ValueCollection<object,int>
    // System.Collections.Generic.Dictionary.ValueCollection<object,long>
    // System.Collections.Generic.Dictionary.ValueCollection<object,object>
    // System.Collections.Generic.Dictionary<Main.MeasureKey,float>
    // System.Collections.Generic.Dictionary<int,byte>
    // System.Collections.Generic.Dictionary<int,int>
    // System.Collections.Generic.Dictionary<int,object>
    // System.Collections.Generic.Dictionary<object,double>
    // System.Collections.Generic.Dictionary<object,int>
    // System.Collections.Generic.Dictionary<object,long>
    // System.Collections.Generic.Dictionary<object,object>
    // System.Collections.Generic.EqualityComparer<Main.MeasureKey>
    // System.Collections.Generic.EqualityComparer<byte>
    // System.Collections.Generic.EqualityComparer<double>
    // System.Collections.Generic.EqualityComparer<float>
    // System.Collections.Generic.EqualityComparer<int>
    // System.Collections.Generic.EqualityComparer<long>
    // System.Collections.Generic.EqualityComparer<object>
    // System.Collections.Generic.EqualityComparer<ushort>
    // System.Collections.Generic.HashSet.Enumerator<int>
    // System.Collections.Generic.HashSet.Enumerator<object>
    // System.Collections.Generic.HashSet.Enumerator<ushort>
    // System.Collections.Generic.HashSet<int>
    // System.Collections.Generic.HashSet<object>
    // System.Collections.Generic.HashSet<ushort>
    // System.Collections.Generic.HashSetEqualityComparer<int>
    // System.Collections.Generic.HashSetEqualityComparer<object>
    // System.Collections.Generic.HashSetEqualityComparer<ushort>
    // System.Collections.Generic.ICollection<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.ICollection<Main.LogEv>
    // System.Collections.Generic.ICollection<Main.Spike>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<Main.MeasureKey,float>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<int,byte>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<int,int>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<object,double>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<object,long>>
    // System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.ICollection<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.ICollection<UnityEngine.Vector2>
    // System.Collections.Generic.ICollection<byte>
    // System.Collections.Generic.ICollection<double>
    // System.Collections.Generic.ICollection<float>
    // System.Collections.Generic.ICollection<int>
    // System.Collections.Generic.ICollection<object>
    // System.Collections.Generic.ICollection<ushort>
    // System.Collections.Generic.IComparer<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.IComparer<Main.LogEv>
    // System.Collections.Generic.IComparer<Main.Spike>
    // System.Collections.Generic.IComparer<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.IComparer<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.IComparer<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.IComparer<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.IComparer<UnityEngine.Vector2>
    // System.Collections.Generic.IComparer<byte>
    // System.Collections.Generic.IComparer<double>
    // System.Collections.Generic.IComparer<float>
    // System.Collections.Generic.IComparer<int>
    // System.Collections.Generic.IComparer<object>
    // System.Collections.Generic.IEnumerable<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.IEnumerable<Main.LogEv>
    // System.Collections.Generic.IEnumerable<Main.Spike>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<Main.MeasureKey,float>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<int,byte>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<int,int>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<object,double>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<object,long>>
    // System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.IEnumerable<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.IEnumerable<UnityEngine.Vector2>
    // System.Collections.Generic.IEnumerable<byte>
    // System.Collections.Generic.IEnumerable<double>
    // System.Collections.Generic.IEnumerable<float>
    // System.Collections.Generic.IEnumerable<int>
    // System.Collections.Generic.IEnumerable<object>
    // System.Collections.Generic.IEnumerable<ushort>
    // System.Collections.Generic.IEnumerator<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.IEnumerator<Main.LogEv>
    // System.Collections.Generic.IEnumerator<Main.Spike>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<Main.MeasureKey,float>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<int,byte>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<int,int>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<object,double>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<object,long>>
    // System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.IEnumerator<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.IEnumerator<UnityEngine.Vector2>
    // System.Collections.Generic.IEnumerator<byte>
    // System.Collections.Generic.IEnumerator<double>
    // System.Collections.Generic.IEnumerator<float>
    // System.Collections.Generic.IEnumerator<int>
    // System.Collections.Generic.IEnumerator<object>
    // System.Collections.Generic.IEnumerator<ushort>
    // System.Collections.Generic.IEqualityComparer<Main.MeasureKey>
    // System.Collections.Generic.IEqualityComparer<int>
    // System.Collections.Generic.IEqualityComparer<object>
    // System.Collections.Generic.IEqualityComparer<ushort>
    // System.Collections.Generic.IList<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.IList<Main.LogEv>
    // System.Collections.Generic.IList<Main.Spike>
    // System.Collections.Generic.IList<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.IList<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.IList<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.IList<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.IList<UnityEngine.Vector2>
    // System.Collections.Generic.IList<byte>
    // System.Collections.Generic.IList<double>
    // System.Collections.Generic.IList<float>
    // System.Collections.Generic.IList<int>
    // System.Collections.Generic.IList<object>
    // System.Collections.Generic.KeyValuePair<Main.MeasureKey,float>
    // System.Collections.Generic.KeyValuePair<int,byte>
    // System.Collections.Generic.KeyValuePair<int,int>
    // System.Collections.Generic.KeyValuePair<int,object>
    // System.Collections.Generic.KeyValuePair<object,double>
    // System.Collections.Generic.KeyValuePair<object,int>
    // System.Collections.Generic.KeyValuePair<object,long>
    // System.Collections.Generic.KeyValuePair<object,object>
    // System.Collections.Generic.LinkedList.Enumerator<object>
    // System.Collections.Generic.LinkedList<object>
    // System.Collections.Generic.LinkedListNode<object>
    // System.Collections.Generic.List.Enumerator<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.List.Enumerator<Main.LogEv>
    // System.Collections.Generic.List.Enumerator<Main.Spike>
    // System.Collections.Generic.List.Enumerator<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.List.Enumerator<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.List.Enumerator<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.List.Enumerator<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.List.Enumerator<UnityEngine.Vector2>
    // System.Collections.Generic.List.Enumerator<byte>
    // System.Collections.Generic.List.Enumerator<double>
    // System.Collections.Generic.List.Enumerator<float>
    // System.Collections.Generic.List.Enumerator<int>
    // System.Collections.Generic.List.Enumerator<object>
    // System.Collections.Generic.List<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.List<Main.LogEv>
    // System.Collections.Generic.List<Main.Spike>
    // System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.List<UnityEngine.Vector2>
    // System.Collections.Generic.List<byte>
    // System.Collections.Generic.List<double>
    // System.Collections.Generic.List<float>
    // System.Collections.Generic.List<int>
    // System.Collections.Generic.List<object>
    // System.Collections.Generic.ObjectComparer<GuandanLan.OnlineRoomInfo>
    // System.Collections.Generic.ObjectComparer<Main.LogEv>
    // System.Collections.Generic.ObjectComparer<Main.Spike>
    // System.Collections.Generic.ObjectComparer<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.ObjectComparer<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.Generic.ObjectComparer<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.Generic.ObjectComparer<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.Generic.ObjectComparer<UnityEngine.Vector2>
    // System.Collections.Generic.ObjectComparer<byte>
    // System.Collections.Generic.ObjectComparer<double>
    // System.Collections.Generic.ObjectComparer<float>
    // System.Collections.Generic.ObjectComparer<int>
    // System.Collections.Generic.ObjectComparer<object>
    // System.Collections.Generic.ObjectEqualityComparer<Main.MeasureKey>
    // System.Collections.Generic.ObjectEqualityComparer<byte>
    // System.Collections.Generic.ObjectEqualityComparer<double>
    // System.Collections.Generic.ObjectEqualityComparer<float>
    // System.Collections.Generic.ObjectEqualityComparer<int>
    // System.Collections.Generic.ObjectEqualityComparer<long>
    // System.Collections.Generic.ObjectEqualityComparer<object>
    // System.Collections.Generic.ObjectEqualityComparer<ushort>
    // System.Collections.Generic.Queue.Enumerator<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.Queue.Enumerator<object>
    // System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.Generic.Queue<object>
    // System.Collections.ObjectModel.ReadOnlyCollection<GuandanLan.OnlineRoomInfo>
    // System.Collections.ObjectModel.ReadOnlyCollection<Main.LogEv>
    // System.Collections.ObjectModel.ReadOnlyCollection<Main.Spike>
    // System.Collections.ObjectModel.ReadOnlyCollection<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Collections.ObjectModel.ReadOnlyCollection<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Collections.ObjectModel.ReadOnlyCollection<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Collections.ObjectModel.ReadOnlyCollection<UnityEngine.EventSystems.RaycastResult>
    // System.Collections.ObjectModel.ReadOnlyCollection<UnityEngine.Vector2>
    // System.Collections.ObjectModel.ReadOnlyCollection<byte>
    // System.Collections.ObjectModel.ReadOnlyCollection<double>
    // System.Collections.ObjectModel.ReadOnlyCollection<float>
    // System.Collections.ObjectModel.ReadOnlyCollection<int>
    // System.Collections.ObjectModel.ReadOnlyCollection<object>
    // System.Comparison<GuandanLan.OnlineRoomInfo>
    // System.Comparison<Main.LogEv>
    // System.Comparison<Main.Spike>
    // System.Comparison<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Comparison<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Comparison<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Comparison<UnityEngine.EventSystems.RaycastResult>
    // System.Comparison<UnityEngine.Vector2>
    // System.Comparison<byte>
    // System.Comparison<double>
    // System.Comparison<float>
    // System.Comparison<int>
    // System.Comparison<object>
    // System.Converter<int,object>
    // System.Converter<object,object>
    // System.Func<System.Collections.Generic.KeyValuePair<object,int>,System.Collections.Generic.KeyValuePair<object,int>,byte>
    // System.Func<System.Threading.Tasks.VoidTaskResult>
    // System.Func<byte>
    // System.Func<double,int,byte>
    // System.Func<float,float>
    // System.Func<int,int>
    // System.Func<int,object>
    // System.Func<object,System.Threading.Tasks.VoidTaskResult>
    // System.Func<object,int>
    // System.Func<object,object,byte>
    // System.Func<object,object,object>
    // System.Func<object,object>
    // System.Func<object>
    // System.IEquatable<Main.MeasureKey>
    // System.Nullable<UnityEngine.Color>
    // System.Nullable<int>
    // System.Predicate<GuandanLan.OnlineRoomInfo>
    // System.Predicate<Main.LogEv>
    // System.Predicate<Main.Spike>
    // System.Predicate<System.Collections.Generic.KeyValuePair<int,object>>
    // System.Predicate<System.Collections.Generic.KeyValuePair<object,int>>
    // System.Predicate<System.Collections.Generic.KeyValuePair<object,object>>
    // System.Predicate<UnityEngine.EventSystems.RaycastResult>
    // System.Predicate<UnityEngine.Vector2>
    // System.Predicate<byte>
    // System.Predicate<double>
    // System.Predicate<float>
    // System.Predicate<int>
    // System.Predicate<object>
    // System.Predicate<ushort>
    // System.ReadOnlySpan<ushort>
    // System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>
    // System.Runtime.CompilerServices.ConfiguredTaskAwaitable.ConfiguredTaskAwaiter<System.Threading.Tasks.VoidTaskResult>
    // System.Runtime.CompilerServices.ConfiguredTaskAwaitable.ConfiguredTaskAwaiter<object>
    // System.Runtime.CompilerServices.ConfiguredTaskAwaitable<System.Threading.Tasks.VoidTaskResult>
    // System.Runtime.CompilerServices.ConfiguredTaskAwaitable<object>
    // System.Runtime.CompilerServices.TaskAwaiter<System.Threading.Tasks.VoidTaskResult>
    // System.Runtime.CompilerServices.TaskAwaiter<object>
    // System.Span<ushort>
    // System.Threading.Tasks.ContinuationResultTaskFromTask<object>
    // System.Threading.Tasks.ContinuationTaskFromResultTask<System.Threading.Tasks.VoidTaskResult>
    // System.Threading.Tasks.ContinuationTaskFromResultTask<object>
    // System.Threading.Tasks.Task<System.Threading.Tasks.VoidTaskResult>
    // System.Threading.Tasks.Task<object>
    // System.Threading.Tasks.TaskFactory.<>c__DisplayClass35_0<System.Threading.Tasks.VoidTaskResult>
    // System.Threading.Tasks.TaskFactory.<>c__DisplayClass35_0<object>
    // System.Threading.Tasks.TaskFactory<System.Threading.Tasks.VoidTaskResult>
    // System.Threading.Tasks.TaskFactory<object>
    // UnityEngine.Events.InvokableCall<UnityEngine.Vector2>
    // UnityEngine.Events.InvokableCall<float>
    // UnityEngine.Events.InvokableCall<object>
    // UnityEngine.Events.UnityAction<UnityEngine.Vector2>
    // UnityEngine.Events.UnityAction<float>
    // UnityEngine.Events.UnityAction<object>
    // UnityEngine.Events.UnityEvent<UnityEngine.Vector2>
    // UnityEngine.Events.UnityEvent<float>
    // UnityEngine.Events.UnityEvent<object>
    // }}

    public void RefMethods()
    {
        // int System.Array.IndexOf<object>(object[],object)
        // int System.Array.IndexOfImpl<object>(object[],object,int,int)
        // System.Void System.Array.Sort<float>(float[])
        // System.Void System.Array.Sort<float>(float[],int,int,System.Collections.Generic.IComparer<float>)
        // System.Void System.Array.Sort<int>(int[])
        // System.Void System.Array.Sort<int>(int[],int,int,System.Collections.Generic.IComparer<int>)
        // System.Collections.Generic.List<object> System.Collections.Generic.List<int>.ConvertAll<object>(System.Converter<int,object>)
        // System.Collections.Generic.List<object> System.Collections.Generic.List<object>.ConvertAll<object>(System.Converter<object,object>)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter<object>,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter<object>&,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter<object>,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter<object>&,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter&,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter<object>,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter<object>&,GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>.AwaitUnsafeOnCompleted<System.Runtime.CompilerServices.TaskAwaiter<object>,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d>(System.Runtime.CompilerServices.TaskAwaiter<object>&,GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.Start<GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d>(GuandanLan.OnlineRelay.<>c__DisplayClass10_0.<<-ctor>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.Start<GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d>(GuandanLan.OnlineRelay.<>c__DisplayClass13_0.<<Send>b__0>d&)
        // System.Void System.Runtime.CompilerServices.AsyncTaskMethodBuilder.Start<GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d>(GuandanLan.OnlineRelay.<>c__DisplayClass14_0.<<Close>b__0>d&)
        // System.Threading.Tasks.Task<object> System.Threading.Tasks.Task.ContinueWith<object>(System.Func<System.Threading.Tasks.Task,object>,System.Threading.Tasks.TaskScheduler)
        // System.Threading.Tasks.Task<object> System.Threading.Tasks.Task.ContinueWith<object>(System.Func<System.Threading.Tasks.Task,object>,System.Threading.Tasks.TaskScheduler,System.Threading.CancellationToken,System.Threading.Tasks.TaskContinuationOptions)
        // System.Threading.Tasks.Task<object> System.Threading.Tasks.Task.Run<object>(System.Func<object>)
        // object UnityEngine.Component.GetComponent<object>()
        // object UnityEngine.Component.GetComponentInChildren<object>()
        // object UnityEngine.Component.GetComponentInChildren<object>(bool)
        // object UnityEngine.Component.GetComponentInParent<object>()
        // object[] UnityEngine.Component.GetComponentsInChildren<object>(bool)
        // object UnityEngine.GameObject.AddComponent<object>()
        // object UnityEngine.GameObject.GetComponent<object>()
        // object UnityEngine.GameObject.GetComponentInChildren<object>(bool)
        // object UnityEngine.GameObject.GetComponentInParent<object>()
        // object UnityEngine.GameObject.GetComponentInParent<object>(bool)
        // object[] UnityEngine.GameObject.GetComponentsInChildren<object>(bool)
        // object UnityEngine.JsonUtility.FromJson<object>(string)
        // object UnityEngine.Object.FindObjectOfType<object>()
        // object UnityEngine.Resources.GetBuiltinResource<object>(string)
        // object UnityEngine.Resources.Load<object>(string)
        // UnityEngine.ResourceRequest UnityEngine.Resources.LoadAsync<object>(string)
        // string string.Join<int>(string,System.Collections.Generic.IEnumerable<int>)
        // string string.JoinCore<int>(System.Char*,int,System.Collections.Generic.IEnumerable<int>)
    }
}
