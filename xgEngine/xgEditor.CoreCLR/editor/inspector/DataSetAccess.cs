// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The data structs of a ComponentDataSet component, read and written through its own members. A project's data
    // components derive from the game's copy of ComponentDataSet (another load context), so they aren't this module's
    // ComponentDataSet and can't be cast to it; the members are looked up by name and cached per type.
    internal sealed class DataSetAccess
    {
        private sealed record Members(PropertyInfo Count, MethodInfo Type, MethodInfo Get, MethodInfo Set);

        private static readonly Dictionary<Type, Members?> _byType = new();

        private readonly object _component;
        private readonly Members _members;

        private DataSetAccess(object component, Members members)
        {
            _component = component;
            _members = members;
        }

        public int Count => (int)_members.Count.GetValue(_component)!;

        public static DataSetAccess? Of(object component)
        {
            Type type = component.GetType();
            if (!_byType.TryGetValue(type, out Members? members))
            {
                members = TypeBridge.Derives(type, typeof(ComponentDataSet)) ? Find(type) : null;
                _byType[type] = members;
            }
            return members is null ? null : new DataSetAccess(component, members);
        }

        public static void Clear() => _byType.Clear();

        public Type DataType(int index) => (Type)_members.Type.Invoke(_component, new object[] { index })!;

        public object? GetData(int index) => _members.Get.Invoke(_component, new object[] { index });

        public void SetData(int index, object value) => _members.Set.Invoke(_component, new object[] { index, value });

        private static Members? Find(Type type)
        {
            PropertyInfo? count = type.GetProperty(nameof(ComponentDataSet.DataCount));
            MethodInfo? dataType = type.GetMethod(nameof(ComponentDataSet.DataType), new[] { typeof(int) });
            MethodInfo? get = type.GetMethod(nameof(ComponentDataSet.GetData), new[] { typeof(int) });
            MethodInfo? set = type.GetMethod(nameof(ComponentDataSet.SetData), new[] { typeof(int), typeof(object) });
            return count is null || dataType is null || get is null || set is null ? null : new Members(count, dataType, get, set);
        }
    }
}
