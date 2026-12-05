// The core library a theme DLL is compiled against instead of .NET's (Native AOT's --systemmodule): the few types the C#
// compiler and the AOT compiler need, and nothing of a runtime. No garbage collector, no exceptions, no type system
// services: a theme's code only handles numbers, pointers and the host's function pointers, so the DLL carries no runtime
// at all and starts nothing when loaded. The objects it describes are made by ShareX, in ShareX's runtime (ThemeHost).
#pragma warning disable CS0169, CS0649, CA1825, IDE0051, IDE0060

namespace System
{
    public class Object
    {
        // The object's type (MethodTable), as the AOT compiler lays objects out. No object is ever made here.
        private IntPtr type;
    }

    public struct Void { }

    public struct Boolean { }

    public struct Char { }

    public struct SByte { }

    public struct Byte { }

    public struct Int16 { }

    public struct UInt16 { }

    public struct Int32 { }

    public struct UInt32 { }

    public struct Int64 { }

    public struct UInt64 { }

    public struct IntPtr { }

    public struct UIntPtr { }

    public struct Single { }

    public struct Double { }

    public abstract class ValueType { }

    public abstract class Enum : ValueType { }

    public struct Nullable<T>
        where T : struct
    {
    }

    public sealed class String
    {
        public readonly int Length;
    }

    public abstract class Array { }

    public abstract class Delegate { }

    public abstract class MulticastDelegate : Delegate { }

    // Static data: the C# compiler makes a ReadOnlySpan<byte> property over a constant byte array point into the DLL's
    // read-only data (an RVA field), through this constructor. The host reads the data in place (Pointer, Length).
    public readonly unsafe struct ReadOnlySpan<T>
    {
        private readonly void* pointer;
        private readonly int length;

        public ReadOnlySpan(void* pointer, int length)
        {
            this.pointer = pointer;
            this.length = length;
        }

        // Only for the syntax: the compiler turns new byte[] { constants } into the RVA data and the constructor above,
        // never into an array (there is no heap); the theme compiler emits nothing else.
        public static implicit operator ReadOnlySpan<T>(T[] array) => default;

        public void* Pointer => this.pointer;

        public int Length => this.length;
    }

    public struct RuntimeTypeHandle { }

    public struct RuntimeMethodHandle { }

    public struct RuntimeFieldHandle { }

    public class Attribute { }

    public enum AttributeTargets
    {
        // Method: the attributes ShareX.Roslyn's TypeFactoryGenerator adds to every compilation use it.
        Method = 0x0040,
        All = 0x7FFF,
    }

    [AttributeUsage(AttributeTargets.All)]
    public sealed class AttributeUsageAttribute : Attribute
    {
        public AttributeUsageAttribute(AttributeTargets targets)
        {
        }

        public bool AllowMultiple { get; set; }

        public bool Inherited { get; set; }
    }

    public class Type { }

    // Block clears, which the AOT compiler's code calls for large structs and stackalloc.
    internal static unsafe class SpanHelpers
    {
        public static void ClearWithoutReferences(ref byte start, nuint length)
        {
            fixed (byte* at = &start)
            {
                for (nuint i = 0; i < length; ++i)
                {
                    at[i] = 0;
                }
            }
        }

        public static void ClearWithReferences(ref IntPtr start, nuint count)
        {
            fixed (IntPtr* at = &start)
            {
                for (nuint i = 0; i < count; ++i)
                {
                    at[i] = 0;
                }
            }
        }

        public static void Memmove(ref byte destination, ref byte source, nuint length) =>
            Buffer.Memmove(ref destination, ref source, length);

        public static void Fill(ref byte start, nuint length, byte value)
        {
            fixed (byte* at = &start)
            {
                for (nuint i = 0; i < length; ++i)
                {
                    at[i] = value;
                }
            }
        }
    }

    // Block copies, which the AOT compiler's code calls for large structs.
    public static unsafe class Buffer
    {
        // There are no garbage-collected references here, so no write barrier: a plain move.
        public static void BulkMoveWithWriteBarrier(ref byte destination, ref byte source, nuint length) =>
            Memmove(ref destination, ref source, length);

        public static void Memmove(ref byte destination, ref byte source, nuint length)
        {
            fixed (byte* to = &destination)
            fixed (byte* from = &source)
            {
                if (to < from)
                {
                    for (nuint i = 0; i < length; ++i)
                    {
                        to[i] = from[i];
                    }
                }
                else
                {
                    for (var i = length; i > 0; --i)
                    {
                        to[i - 1] = from[i - 1];
                    }
                }
            }
        }
    }
}

namespace System.Runtime.CompilerServices
{
    public static class RuntimeHelpers
    {
        public static unsafe int OffsetToStringData => sizeof(IntPtr) + sizeof(int);
    }

    public static class RuntimeFeature
    {
        public const string UnmanagedSignatureCallingConvention = nameof(UnmanagedSignatureCallingConvention);

        // nint is IntPtr, with its arithmetic.
        public const string NumericIntPtr = nameof(NumericIntPtr);
    }

    public class CallConvStdcall { }

    public class CallConvSuppressGCTransition { }

    public sealed class IsVolatile { }
}

namespace System.Runtime.InteropServices
{
    [AttributeUsage(AttributeTargets.All)]
    public sealed class UnmanagedCallersOnlyAttribute : Attribute
    {
        public string EntryPoint;
        public Type[] CallConvs;
    }

    [AttributeUsage(AttributeTargets.All)]
    public sealed class SuppressGCTransitionAttribute : Attribute { }
}

namespace System.Runtime
{
    // Casts and array stores: the AOT compiler resolves these helpers by name. A theme has no objects, so none runs.
    internal static unsafe class TypeCast
    {
        public static object IsInstanceOfAny(void* type, object obj) => obj;

        public static object IsInstanceOfInterface(void* type, object obj) => obj;

        public static object IsInstanceOfClass(void* type, object obj) => obj;

        public static object IsInstanceOfException(void* type, object obj) => obj;

        public static object CheckCastAny(void* type, object obj) => obj;

        public static object CheckCastInterface(void* type, object obj) => obj;

        public static object CheckCastClass(void* type, object obj) => obj;

        public static object CheckCastClassSpecial(void* type, object obj) => obj;

        public static void StelemRef(object[] array, nint index, object obj)
        {
        }

        public static ref object LdelemaRef(object[] array, nint index, void* elementType) => ref LdelemaRef(array, index, elementType);
    }

    // The AOT compiler's own attribute: the method is exported under that symbol, with no transition.
    [AttributeUsage(AttributeTargets.All)]
    internal sealed class RuntimeExportAttribute : Attribute
    {
        public RuntimeExportAttribute(string entry)
        {
        }
    }
}

namespace Internal.Runtime.CompilerHelpers
{
    using System;
    using System.Runtime;

    // The helpers the AOT compiler's code calls around an exported (reverse P/Invoke) entry point: a runtime would attach
    // the thread and switch the garbage collector's mode there. With no runtime, there is nothing to do.
    internal static class StartupCodeHelpers
    {
        [RuntimeExport("RhpReversePInvoke")]
        private static void RhpReversePInvoke(IntPtr frame)
        {
        }

        [RuntimeExport("RhpReversePInvokeReturn")]
        private static void RhpReversePInvokeReturn(IntPtr frame)
        {
        }

        // A loop's chance for the garbage collector to run: there is none.
        [RuntimeExport("RhpGcPoll")]
        private static void RhpGcPoll()
        {
        }
    }
}
