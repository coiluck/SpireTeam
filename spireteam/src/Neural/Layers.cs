using System;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using V = System.Numerics.Vector<float>;

namespace SpireTeam.Neural;

internal sealed partial class T
{
    private float[]? packed;
    private static readonly ParallelOptions TwoLanes = new() { MaxDegreeOfParallelism = 2 };

    // Rearrange a reused projection into contiguous panels, only once per weight matrix.
    // Other tensor operations always see its original values.
    private float[] Panels(int width)
    {
        if (Volatile.Read(ref packed) is { } cached) return cached;
        int channels = Shape[0], inner = Shape[1];
        int groups = (channels + width - 1) / width;
        var p = new float[groups*width*inner];
        for (int i = 0; i < channels; ++i)
        {
            int start = i / width * width * inner + i % width;
            for (int j = 0; j < inner; ++j) p[start + j*width] = At(i*inner+j);
        }
        return Interlocked.CompareExchange(ref packed, p, null) ?? p;
    }

    internal static T Linear(T x, T weights, T? bias)
    {
        int k = x.Shape[^1], n = weights.Shape[0], rows = x.Count / k;
        if (weights.Shape.Length != 2 || weights.Shape[1] != k)
            throw new InvalidDataException($"Linear {x} x {weights}");
        var result = new T(x.With(x.Shape.Length-1,n));
        if (rows == 0) return result;
        if (!x.dense) x = Clone(x);
        int width = V.Count*4;
        if (n % width != 0 || rows < 3 || !Vector.IsHardwareAccelerated)
        {
            if (!weights.dense) weights = Clone(weights);
            for (int row = 0; row < rows; row++)
                for (int c = 0; c < n; c++)
                    result.Data[row*n+c] = Dot(x.Data, x.Start+row*k, weights.Data, weights.Start+c*k, k)
                        + (bias?.At(c) ?? 0);
            return result;
        }

        float[] source = x.Data, dst = result.Data, w = weights.Panels(width);
        int offset = x.Start;
        void Project(int from, int to)
        {
            for (int col = from; col < to; col += width)
            {
                int v = V.Count, w0 = col*k;
                V b0 = default, b1 = default, b2 = default, b3 = default;
                if (bias != null)
                {
                    b0 = new V(bias.Data,bias.Start+col);
                    b1 = new V(bias.Data,bias.Start+col+v);
                    b2 = new V(bias.Data,bias.Start+col+2*v);
                    b3 = new V(bias.Data,bias.Start+col+3*v);
                }
                for (int row = 0; row < rows; row += 3)
                {
                    V a0=b0, a1=b1, a2=b2, a3=b3, d0=b0, d1=b1, d2=b2, d3=b3, e0=b0, e1=b1, e2=b2, e3=b3;
                    int s0=offset+row*k, s1=row+1<rows?s0+k:s0, s2=row+2<rows?s1+k:s0;
                    for (int j = 0, p = w0; j < k; j++, p += width)
                    {
                        V a = new(source[s0+j]), d = new(source[s1+j]), e = new(source[s2+j]);
                        V f = new(w,p);
                        a0=Vector.MultiplyAddEstimate(a,f,a0);
                        d0=Vector.MultiplyAddEstimate(d,f,d0);
                        e0=Vector.MultiplyAddEstimate(e,f,e0);
                        f = new(w,p+v);
                        a1=Vector.MultiplyAddEstimate(a,f,a1);
                        d1=Vector.MultiplyAddEstimate(d,f,d1);
                        e1=Vector.MultiplyAddEstimate(e,f,e1);
                        f = new(w,p+2*v);
                        a2=Vector.MultiplyAddEstimate(a,f,a2);
                        d2=Vector.MultiplyAddEstimate(d,f,d2);
                        e2=Vector.MultiplyAddEstimate(e,f,e2);
                        f = new(w,p+3*v);
                        a3=Vector.MultiplyAddEstimate(a,f,a3);
                        d3=Vector.MultiplyAddEstimate(d,f,d3);
                        e3=Vector.MultiplyAddEstimate(e,f,e3);
                    }
                    int o = row*n+col;
                    a0.CopyTo(dst,o); a1.CopyTo(dst,o+v); a2.CopyTo(dst,o+2*v); a3.CopyTo(dst,o+3*v);
                    if (row+1 >= rows) break;
                    o += n;
                    d0.CopyTo(dst,o); d1.CopyTo(dst,o+v); d2.CopyTo(dst,o+2*v); d3.CopyTo(dst,o+3*v);
                    if (row+2 >= rows) break;
                    o += n;
                    e0.CopyTo(dst,o); e1.CopyTo(dst,o+v); e2.CopyTo(dst,o+2*v); e3.CopyTo(dst,o+3*v);
                }
            }
        }
        if ((long)n*k*rows >= 8_000_000 && n >= 2*width && Environment.ProcessorCount >= 6)
        {
            int middle = n / (2*width) * width;
            Parallel.Invoke(TwoLanes, () => Project(0, middle), () => Project(middle, n));
        }
        else Project(0, n);
        return result;
    }

    private static float Dot(float[] a, int x, float[] b, int y, int size)
    {
        int i=0;
        V acc=default;
        for (; i+V.Count<=size; i+=V.Count)
            acc=Vector.MultiplyAddEstimate(new V(a,x+i), new V(b,y+i), acc);
        float sum=Vector.Sum(acc);
        for (; i<size; ++i) sum += a[x+i]*b[y+i];
        return sum;
    }

    internal static T LayerNorm(T x, int[] norm, T? weight, T? bias, float eps)
    {
        int d = Product(norm);
        var y = new T(x.Shape);
        for (int row = 0; row < x.Count; row+=d)
        {
            double sum = 0;
            for (int j=0; j<d; ++j) sum += x.At(row+j);
            float mean = (float)(sum/d);
            double var = 0;
            for (int j=0; j<d; ++j)
            {
                float diff = x.At(row+j) - mean;
                var += diff*diff;
            }
            float inv = 1f/MathF.Sqrt((float)(var/d)+eps);
            for (int j=0; j<d; ++j)
                y.Data[row+j] = (x.At(row+j)-mean)*inv*(weight?.At(j) ?? 1) + (bias?.At(j) ?? 0);
        }
        return y;
    }

    internal static T Attention(T q, T k, T v, T mask)
    {
        int heads = q.Shape[1], tokens = q.Shape[2], size = q.Shape[3];
        if (q.Shape[0]!=1 || mask.Count!=tokens || q.stride[3]!=1 || k.stride[3]!=1 || v.stride[3]!=1)
            throw new InvalidDataException("Unexpected self-attention input");
        var result = new T(q.Shape);
        var scores = new float[tokens];
        float scale = 1f/MathF.Sqrt(size);
        for (int h=0; h<heads; h++)
        {
            int baseKey=k.Start+h*k.stride[1], baseValue=v.Start+h*v.stride[1];
            for (int i=0; i<tokens; i++)
            {
                int query=q.Start+h*q.stride[1]+i*q.stride[2];
                float max=float.NegativeInfinity;
                for (int j=0; j<tokens; j++)
                {
                    scores[j]=mask.At(j)!=0 ? scale*Dot(q.Data,query,k.Data,baseKey+j*k.stride[2],size)
                        : float.NegativeInfinity;
                    max=MathF.Max(max,scores[j]);
                }
                float sum=0;
                for (int j=0; j<tokens; j++) sum += scores[j]=MathF.Exp(scores[j]-max);
                int dst=(h*tokens+i)*size;
                for (int j=0; j<tokens; j++)
                {
                    if (scores[j]==0) continue;
                    int p=baseValue+j*v.stride[2];
                    float alpha=scores[j]/sum;
                    V factor = new(alpha);
                    int c=0;
                    for (; c+V.Count<=size; c+=V.Count)
                    {
                        V val = new(v.Data,p+c);
                        Vector.MultiplyAddEstimate(val,factor,new V(result.Data,dst+c)).CopyTo(result.Data,dst+c);
                    }
                    for (; c<size; c++) result.Data[dst+c]+=alpha*v.Data[p+c];
                }
            }
        }
        return result;
    }
}
