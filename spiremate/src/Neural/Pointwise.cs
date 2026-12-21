using System;
using System.IO;
using System.Linq;

namespace SpireMate.Neural;

internal sealed partial class T
{
    internal enum U { Neg, Abs, Sign, Log1P, Round, Not, Gelu }
    internal enum B { Add, Sub, Rsub, Mul, Div, Remainder, Floor, And, Or, Rshift,
                      Eq, Ne, Ge, Gt, Le, Lt, Minimum, Maximum }

    internal static T Unary(T a, U op)
    {
        T result = new(a.Shape);
        for (int i = 0; i < result.Count; ++i)
        {
            float x = a.At(i);
            result.Data[i] = op switch
            {
                U.Sign => x > 0 ? 1 : x < 0 ? -1 : 0,
                U.Abs => MathF.Abs(x),
                U.Neg => -x,
                U.Not => x == 0 ? 1 : 0,
                U.Round => MathF.Round(x),
                U.Log1P => (float)Math.Log(1.0 + x),
                U.Gelu => 0.5f*x*(1f + MathF.Tanh(0.7978845608028654f*(x + 0.044715f*x*x*x))),
                _ => throw new ArgumentException(nameof(op))
            };
        }
        return result;
    }

    internal static T ConvertTo(T a, int dtype)
    {
        // The network uses integral feature ids, booleans and floating point activations.
        // Most intermediate casts (including int16 -> int32) are exact identities.
        for (int i = 0; i < a.Count; i++)
        {
            float x = a.At(i);
            if (x == Cast(x, dtype)) continue;
            var result = Clone(a);
            for (int j = i; j < result.Count; j++) result.Data[j] = Cast(result.Data[j], dtype);
            return result;
        }
        return a;
    }
    private static float Cast(float x, int dtype) => dtype switch
    {
        0 => unchecked((byte)(int)x),
        1 => unchecked((sbyte)(int)x),
        2 => unchecked((short)(int)x),
        3 or 4 => MathF.Truncate(x),
        11 => x != 0 ? 1 : 0,
        _ => x
    };

    internal static T Binary(T left, T right, B op, bool inplace = false)
    {
        int[] shape = Common(left.Shape, right.Shape);
        T a = Broadcast(left, shape), b = Broadcast(right, shape);
        var dst = inplace ? left : new T(shape);
        if (a.Count != dst.Count) throw new InvalidDataException("In-place target shape");
        for (int i = 0; i < dst.Count; ++i)
        {
            float x = a.At(i), y = b.At(i);
            dst.Data[dst.Pos(i)] = op switch
            {
                B.Add => x+y, B.Sub => x-y, B.Rsub => y-x, B.Mul => x*y,
                B.Div => x/y, B.Floor => MathF.Floor(x/y),
                B.Remainder => x - MathF.Floor(x/y)*y,
                B.And => (int)x & (int)y, B.Or => (int)x | (int)y, B.Rshift => (int)x >> (int)y,
                B.Eq => x == y ? 1 : 0, B.Ne => x != y ? 1 : 0,
                B.Lt => x < y ? 1 : 0, B.Le => x <= y ? 1 : 0,
                B.Gt => x > y ? 1 : 0, B.Ge => x >= y ? 1 : 0,
                B.Minimum => MathF.Min(x,y), B.Maximum => MathF.Max(x,y),
                _ => throw new ArgumentException(nameof(op))
            };
        }
        return dst;
    }

    internal static T Clamp(T a, T? lo, T? hi, bool inplace)
    {
        T result = inplace ? a : new T(a.Shape);
        if (lo != null) lo = Broadcast(lo, a.Shape);
        if (hi != null) hi = Broadcast(hi, a.Shape);
        for (int i = 0; i < a.Count; i++)
        {
            float x = a.At(i);
            if (lo != null) x = MathF.Max(x,lo.At(i));
            if (hi != null) x = MathF.Min(x,hi.At(i));
            result.Data[result.Pos(i)] = x;
        }
        return result;
    }
    internal static T Where(T mask, T yes, T no)
    {
        int[] shape = Common(mask.Shape, Common(yes.Shape, no.Shape));
        mask = Broadcast(mask,shape);
        yes = Broadcast(yes,shape);
        no = Broadcast(no,shape);
        T result = new(shape);
        for (int i = 0; i < result.Count; i++)
            result.Data[i] = mask.At(i) != 0 ? yes.At(i) : no.At(i);
        return result;
    }

    internal static T AddMul(T bias, T a, T b, T target)
    {
        for (int i = 0; i < target.Count; i++)
            target.Data[target.Pos(i)] = bias.At(i) + a.At(i) * b.At(i);
        return target;
    }

    internal static T Sum(T a, int[] axes) => Reduce(a, axes.Single(), false);
    internal static T Any(T a, int axis) => Reduce(a, axis, true);
    private static T Reduce(T a, int axis, bool any)
    {
        axis = a.Axis(axis);
        int n = a.Shape[axis], inner = Product(a.Shape.AsSpan(axis+1));
        T result = new(Omit(a.Shape,axis));
        for (int i = 0; i < result.Count; i++)
        {
            int start = i/inner*n*inner + i%inner;
            float sum = 0;
            for (int j = 0; j < n; j++) sum += a.At(start + j*inner);
            result.Data[i] = any ? (sum > 0 ? 1 : 0) : sum;
        }
        return result;
    }
    internal static T CumSum(T a)
    {
        if (a.Shape.Length != 1) throw new ArgumentException(nameof(a));
        var result = new T(a.Shape);
        float sum = 0;
        for (int i = 0; i < a.Count; i++) result.Data[i] = sum += a.At(i);
        return result;
    }
    internal static T[] Sort(T a)
    {
        if (a.Shape.Length != 1) throw new ArgumentException(nameof(a));
        var sorted = Clone(a);
        var indices = Range(a.Count);
        Array.Sort(sorted.Data, indices.Data, 0, a.Count);
        return [sorted, indices];
    }
}
