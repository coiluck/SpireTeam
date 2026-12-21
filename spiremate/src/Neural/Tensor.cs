// CPU tensors used by the build-time-generated SpireNet actor. One observation per batch.
// No native libraries, runtime code generation or executable model format.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace SpireMate.Neural;

internal sealed partial class T
{
    internal readonly int[] Shape;
    internal readonly int Count;
    internal readonly float[] Data;
    internal readonly int Start;
    private readonly int[] stride;
    private readonly bool dense;

    [ThreadStatic] private static Scratch? current;

    // Each inference runs synchronously on one worker thread. Weight tensors are read-only
    // and live outside this scope. Views remain valid for the whole forward pass.
    internal sealed class Scratch : IDisposable
    {
        private readonly List<float[]> borrowed = new();
        internal long Bytes { get; private set; }
        internal Scratch()
        {
            if (current != null) throw new InvalidOperationException("Nested tensor scope");
            current = this;
        }
        internal float[] Take(int count)
        {
            var data = ArrayPool<float>.Shared.Rent(count);
            data.AsSpan(0, count).Clear();
            borrowed.Add(data);
            Bytes += data.Length * 4L;
            return data;
        }
        public void Dispose()
        {
            current = null;
            foreach (var arr in borrowed) ArrayPool<float>.Shared.Return(arr);
            borrowed.Clear();
        }
    }

    private static int Product(ReadOnlySpan<int> shape)
    {
        int n = 1;
        foreach (int d in shape)
        {
            if (d < 0) throw new InvalidDataException("Negative extent");
            n = checked(n * d);
        }
        return n;
    }

    private static int[] Strides(int[] shape)
    {
        var strides = new int[shape.Length];
        int n = 1;
        for (int i = shape.Length - 1; i >= 0; i--)
        {
            strides[i] = n;
            n = checked(n * shape[i]);
        }
        return strides;
    }

    private T(int[] shape, float[]? data = null, int offset = 0, int[]? steps = null)
    {
        Count = Product(shape);
        if (Count > 64 * 1024 * 1024) throw new InvalidDataException("Unexpected activation size");
        Shape = shape;
        Start = offset;
        Data = data ?? (Count >= 512 && current != null ? current.Take(Count) : new float[Count]);
        stride = steps ?? Strides(shape);
        dense = true;
        if (steps != null)
        {
            int s = 1;
            for (int k = shape.Length - 1; k >= 0; --k)
            {
                if (shape[k] > 1 && steps[k] != s) dense = false;
                s *= shape[k];
            }
        }
    }

    internal static T Of(float[] values, params int[] shape)
    {
        if (values.Length != Product(shape)) throw new InvalidDataException("Bad tensor shape");
        return new T(shape, values);
    }
    private static readonly T zero = Of([0f]), one = Of([1f]);
    public static implicit operator T(float x) => x == 0 ? zero : x == 1 ? one : Of([x]);
    internal static int Dim(T t) => t.Count == 1 ? checked((int)t.Data[t.Start]) :
        throw new ArgumentException("Expected scalar");
    internal static int Size(T t, int axis) => t.Shape[t.Axis(axis)];
    private int Axis(int i) => i < 0 ? i + Shape.Length : i;
    public override string ToString() => "[" + string.Join(",", Shape) + "]";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Pos(int i)
    {
        if (dense) return Start + i;
        int p = Start;
        for (int k = Shape.Length - 1; k > 0; k--)
        {
            int j = i / Shape[k];
            p += (i - j * Shape[k]) * stride[k];
            i = j;
        }
        return p + i * stride[0];
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal float At(int i) => Data[Pos(i)];

    private int[] With(int axis, int n)
    {
        int[] shape = (int[])Shape.Clone();
        shape[axis] = n;
        return shape;
    }

    private void CopyTo(int i, float[] dst, int j, int n)
    {
        if (n == 0) return;
        if (dense) Array.Copy(Data, Start + i, dst, j, n);
        else for (int k = 0; k < n; k++) dst[j+k] = At(i+k);
    }
    internal static T Clone(T a)
    {
        T result = new(a.Shape);
        a.CopyTo(0, result.Data, 0, a.Count);
        return result;
    }

    internal static T Range(int end) => Range(0, end);
    internal static T Range(int start, int end, int step = 1)
    {
        if (step <= 0) throw new ArgumentException(nameof(step));
        var v = new T([Math.Max(0, (end - start + step - 1) / step)]);
        for (int i = 0; i < v.Count; ++i) v.Data[i] = start + i * step;
        return v;
    }
    internal static T Full(int[] shape, T val)
    {
        T t = new(shape);
        float f = val.At(0);
        if (f != 0) t.Data.AsSpan(0, t.Count).Fill(f);
        return t;
    }
    internal static T Fill(T dst, T val)
    {
        float f = val.At(0);
        if (dst.dense) dst.Data.AsSpan(dst.Start, dst.Count).Fill(f);
        else for (int i = 0; i < dst.Count; i++) dst.Data[dst.Pos(i)] = f;
        return dst;
    }
    internal static T CopyInto(T dst, T from)
    {
        T src = Broadcast(from, dst.Shape);
        if (dst.dense) src.CopyTo(0, dst.Data, dst.Start, dst.Count);
        else for (int i = 0; i < dst.Count; i++) dst.Data[dst.Pos(i)] = src.At(i);
        return dst;
    }
    internal static T Reshape(T a, int[] shape)
    {
        int missing = Array.IndexOf(shape, -1);
        if (missing >= 0)
        {
            shape[missing] = 1;
            shape[missing] = a.Count / Product(shape);
        }
        if (Product(shape) != a.Count) throw new InvalidDataException("Inconsistent reshape " + a);
        if (!a.dense) a = Clone(a);
        return new T(shape, a.Data, a.Start);
    }
    internal static T Slice(T a, int dim, int lo, int hi)
    {
        int axis = a.Axis(dim), size = a.Shape[axis];
        lo = Math.Clamp(lo < 0 ? lo + size : lo, 0, size);
        hi = Math.Clamp(hi < 0 ? hi + size : hi, lo, size);
        return lo == 0 && hi == size ? a :
            new T(a.With(axis, hi - lo), a.Data, a.Start + lo * a.stride[axis], a.stride);
    }
    private static int[] Omit(int[] xs, int pos)
    {
        var output = new int[xs.Length - 1];
        Array.Copy(xs, output, pos);
        Array.Copy(xs, pos+1, output, pos, output.Length-pos);
        return output;
    }
    private static int[] Insert(int[] xs, int pos, int elem)
    {
        var output = new int[xs.Length + 1];
        Array.Copy(xs, output, pos);
        output[pos] = elem;
        Array.Copy(xs, pos, output, pos+1, xs.Length-pos);
        return output;
    }
    internal static T Select(T a, int dim, int idx)
    {
        int axis = a.Axis(dim);
        if (idx < 0) idx += a.Shape[axis];
        if ((uint)idx >= a.Shape[axis]) throw new IndexOutOfRangeException("Select " + a + " at " + idx);
        return new T(Omit(a.Shape,axis), a.Data, a.Start + idx * a.stride[axis], Omit(a.stride,axis));
    }
    internal static T Squeeze(T a, int dim) => Size(a,dim) == 1 ? Select(a,dim,0) : a;
    internal static T Unsqueeze(T a, int dim)
    {
        int axis = dim < 0 ? a.Shape.Length + dim + 1 : dim;
        return new T(Insert(a.Shape,axis,1), a.Data, a.Start, Insert(a.stride,axis,0));
    }
    internal static T Permute(T a, int[] axes)
    {
        return new T(axes.Select(i => a.Shape[i]).ToArray(), a.Data, a.Start,
            axes.Select(i => a.stride[i]).ToArray());
    }
    internal static T Transpose(T a, int x, int y)
    {
        var axes = Enumerable.Range(0, a.Shape.Length).ToArray();
        (axes[x],axes[y]) = (axes[y],axes[x]);
        return Permute(a, axes);
    }
    internal static T Expand(T a, int[] shape)
    {
        for (int i = 0; i < shape.Length; i++)
            if (shape[i] == -1) shape[i] = a.Shape[i + a.Shape.Length - shape.Length];
        return Broadcast(a, shape);
    }
    private static int[] Common(int[] l, int[] r)
    {
        if (l.AsSpan().SequenceEqual(r) || r.Length == 0) return l;
        if (l.Length == 0) return r;
        int[] shape = new int[Math.Max(l.Length,r.Length)];
        for (int j = 1; j <= shape.Length; j++)
        {
            int x = j <= l.Length ? l[^j] : 1, y = j <= r.Length ? r[^j] : 1;
            if (x != y && x != 1 && y != 1) throw new InvalidDataException($"Cannot combine {x} and {y}");
            shape[^j] = x == 1 ? y : x;
        }
        return shape;
    }
    private static T Broadcast(T a, int[] shape)
    {
        if (a.Shape.AsSpan().SequenceEqual(shape)) return a;
        int offset = shape.Length - a.Shape.Length;
        if (offset < 0) throw new InvalidDataException("Invalid broadcast rank");
        int[] steps = new int[shape.Length];
        for (int j = 0; j < a.Shape.Length; j++)
        {
            if (a.Shape[j] == 1) continue;
            if (a.Shape[j] != shape[offset+j]) throw new InvalidDataException("Invalid broadcast shape");
            steps[offset+j] = a.stride[j];
        }
        return new T(shape, a.Data, a.Start, steps);
    }

    internal static T[] Split(T t, int[] widths, int axis)
    {
        int p = 0;
        T[] parts = new T[widths.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = Slice(t, axis, p, p + widths[i]);
            p += widths[i];
        }
        if (p != Size(t, axis)) throw new InvalidDataException("Split width");
        return parts;
    }
    internal static T[] Chunk(T t, int n, int axis)
    {
        int w = Size(t,axis) / n;
        return Split(t, Enumerable.Repeat(w, n).ToArray(), axis);
    }
    internal static T[] Unbind(T t, int axis) =>
        Enumerable.Range(0,Size(t,axis)).Select(i => Select(t,axis,i)).ToArray();

    internal static T Cat(T[] items, int dim)
    {
        var first = items[0];
        int axis = first.Axis(dim);
        int before = Product(first.Shape.AsSpan(0,axis)), after = Product(first.Shape.AsSpan(axis+1));
        var output = new T(first.With(axis,items.Sum(t => t.Shape[axis])));
        int p = 0;
        for (int b = 0; b < before; ++b)
        {
            foreach (var t in items)
            {
                int chunk = t.Shape[axis] * after;
                t.CopyTo(b * chunk, output.Data, p, chunk);
                p += chunk;
            }
        }
        return output;
    }
    internal static T Stack(T[] items, int axis) => Cat(items.Select(t => Unsqueeze(t,axis)).ToArray(),axis);
    internal static T RepeatRows(T x, int count, bool flatten)
    {
        int n = flatten ? x.Count : x.Shape[0];
        var result = new T(flatten ? [n*count] : x.With(0,n*count));
        if (n == 0) return result;
        int size = x.Count / n;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < count; j++)
                x.CopyTo(i * size, result.Data, (i * count + j)*size, size);
        return result;
    }
}
