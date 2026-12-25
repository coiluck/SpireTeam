using System;
using System.IO;
using System.Linq;

namespace SpireTeam.Neural;

internal sealed partial class T
{
    private static int CheckedIndex(float value, int length)
    {
        int i = (int)value;
        if ((uint)i >= length) throw new IndexOutOfRangeException($"Invalid row {value} of {length}");
        return i;
    }

    internal static T Index(T a, T?[] indices) => indices.Length switch
    {
        1 => Rows(a, indices[0]!),
        2 when indices[0] == null => IndexSelect(a, 1, indices[1]!),
        _ => throw new InvalidDataException("Unexpected indexing pattern")
    };

    // Embed every element of ids by replacing it with a row of the table.
    internal static T Rows(T table, T ids)
    {
        int[] shape = [.. ids.Shape, .. table.Shape.AsSpan(1)];
        var output = new T(shape);
        int n = table.Shape[0], size = Product(table.Shape.AsSpan(1));
        for (int j = 0; j < ids.Count; j++)
        {
            float raw = ids.At(j);
            int row = CheckedIndex(raw < 0 ? n+raw : raw, n);
            table.CopyTo(row * size, output.Data, j*size, size);
        }
        return output;
    }

    internal static T IndexSelect(T table, int axis, T ids)
    {
        if (axis == 0 && ids.Shape.Length == 1) return Rows(table, ids);
        var output = new T(table.With(axis,ids.Count));
        int outer = Product(table.Shape.AsSpan(0,axis)), inner = Product(table.Shape.AsSpan(axis+1));
        int old = table.Shape[axis], p = 0;
        for (int o = 0; o < outer; ++o)
            for (int j = 0; j < ids.Count; ++j)
            {
                int k = CheckedIndex(ids.At(j),old);
                table.CopyTo((o*old+k)*inner,output.Data,p,inner);
                p += inner;
            }
        return output;
    }

    internal static T Gather(T src, int axis, T ids)
    {
        if (src.Shape.Length != 2 || axis != 1 || src.Shape[0] != ids.Shape[0])
            throw new InvalidDataException("Expected a row-wise gather");
        var output = new T(ids.Shape);
        for (int j = 0; j < ids.Count; j++)
            output.Data[j] = src.At(j / ids.Shape[1] * src.Shape[1] + CheckedIndex(ids.At(j),src.Shape[1]));
        return output;
    }

    internal static T Scatter(T dst, int axis, T ids, T values, int mode, bool inplace)
    {
        if (!inplace) dst = Clone(dst);
        if (ids.Shape.Length != dst.Shape.Length || (axis != 0 && axis != 1))
            throw new InvalidDataException("Scatter rank");
        int n = dst.Shape[axis], inner = Product(dst.Shape.AsSpan(axis+1));
        int idWidth = ids.Shape[axis];
        bool scalar = values.Count == 1;
        for (int j = 0; j < ids.Count; j++)
        {
            int k = CheckedIndex(ids.At(j), n);
            int row = axis == 0 ? 0 : j / (idWidth * inner);
            int offset = (row*n + k)*inner + j%inner;
            float v = scalar ? values.At(0) : values.At(j);
            int p = dst.Pos(offset);
            dst.Data[p] = mode == 0 ? v : mode < 0 ?
                MathF.Min(dst.Data[p],v) : MathF.Max(dst.Data[p],v);
        }
        return dst;
    }

    internal static T IndexCopy(T dst, int axis, T ids, T values) =>
        PutRows(dst, axis, ids, values, false);
    internal static T IndexAdd(T dst, int axis, T ids, T values) =>
        PutRows(dst, axis, ids, values, true);
    private static T PutRows(T original, int axis, T ids, T values, bool add)
    {
        T dst = Clone(original);
        int width = Product(dst.Shape.AsSpan(1));
        if (axis != 0 || ids.Count * width != values.Count)
            throw new InvalidDataException("Expected index_add/index_copy along axis 0");
        for (int j = 0; j < ids.Count; j++)
        {
            int off = CheckedIndex(ids.At(j), dst.Shape[0])*width;
            if (!add) values.CopyTo(j*width,dst.Data,off,width);
            else for (int c = 0; c < width; c++) dst.Data[off+c] += values.At(j*width+c);
        }
        return dst;
    }

    internal static T Bag(T weights, T ids, T offsets)
    {
        int dim = weights.Shape[1];
        var output = new T([offsets.Count,dim]);
        for (int i = 0; i < offsets.Count; i++)
        {
            int end = i+1 < offsets.Count ? (int)offsets.At(i+1) : ids.Count;
            for (int k = (int)offsets.At(i); k < end; k++)
            {
                int row = CheckedIndex(ids.At(k),weights.Shape[0]);
                if (row == 0) continue;
                for (int j = 0; j < dim; j++) output.Data[i*dim+j] += weights.At(row*dim+j);
            }
        }
        return output;
    }
}
