// Single-frame port of spire/tokenize.py from YuuLuo (MIT), one to four seats.
// An encoded observation is immutable once it leaves the Godot main thread.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using static SpireTeam.Neural.Layout_IRONCLAD;

namespace SpireTeam.Neural;

internal sealed partial class Observation
{
    private const int Seats=0, Cards=1, Vars=2, Creatures=3, Powers=4, Intents=5, Relics=6,
        Potions=7, Nodes=10, Edges=11, Options=12, Refs=13, Actions=15, Forecast=16, Turn=17,
        Foe=18, Route=19, Ahead=20, StructRef=21, PubRun=22, PubCard=23, PubFoe=24,
        PubCardExtra=25, PubNode=26, PubParent=27;
    private const int Width = 32;
    private readonly int[][][] tables = new int[28][][];
    private readonly int[] global;
    private readonly int episode;
    private readonly int[] origin = new int[28];
    private readonly int[][] columns;
    private readonly bool structured, potionBan, rewardBan;
    private readonly Dictionary<(int Table,int Row,int Target),int> targets = new();
    private readonly bool[] seatsWithActions = new bool[4];

    internal Observation(byte[] frame, Actor net)
    {
        (columns, structured, potionBan, rewardBan) = net.Role switch
        {
            "UNIVERSAL" => (Layout_UNIVERSAL.Columns, Layout_UNIVERSAL.Struct != 0, Layout_UNIVERSAL.PotionBan != 0, Layout_UNIVERSAL.RewardBan != 0),
            "SILENT" => (Layout_SILENT.Columns, Layout_SILENT.Struct != 0, Layout_SILENT.PotionBan != 0, Layout_SILENT.RewardBan != 0),
            "DEFECT" => (Layout_DEFECT.Columns, Layout_DEFECT.Struct != 0, Layout_DEFECT.PotionBan != 0, Layout_DEFECT.RewardBan != 0),
            "NECROBINDER" => (Layout_NECROBINDER.Columns, Layout_NECROBINDER.Struct != 0, Layout_NECROBINDER.PotionBan != 0, Layout_NECROBINDER.RewardBan != 0),
            "REGENT" => (Layout_REGENT.Columns, Layout_REGENT.Struct != 0, Layout_REGENT.PotionBan != 0, Layout_REGENT.RewardBan != 0),
            "FOOL" => (Layout_FOOL.Columns, Layout_FOOL.Struct != 0, Layout_FOOL.PotionBan != 0, Layout_FOOL.RewardBan != 0),
            "IRONCLAD" => (Layout_IRONCLAD.Columns, Layout_IRONCLAD.Struct != 0, Layout_IRONCLAD.PotionBan != 0, Layout_IRONCLAD.RewardBan != 0),
            _ => throw new InvalidDataException("Unsupported policy layout " + net.Role)
        };
        ReadOnlySpan<int> words = MemoryMarshal.Cast<byte,int>(frame);
        if (words.Length < 160 || frame.Length > 16*1024*1024 || words[0]!=1112494163 ||
            words[3]!=net.VocabHash || words[4]!=net.CatalogHash || words[7]!=frame.Length ||
            words[8] is < 16 or > 27 || words[9]!=64)
            throw new InvalidDataException("Invalid SpireNet observation");
        global = words.Slice(16,64).ToArray();
        if (global[2] is < 1 or > 4) throw new InvalidDataException("Unsupported team size");
        episode = words[5];
        Array.Fill(tables, Array.Empty<int[]>());
        int pos = 160;
        for (int id = 0; id < words[8]; id++)
        {
            int index = id < 16 ? 80+id*5 : pos;
            if (id >= 16) pos = checked(pos+5);
            int wire = words[index], t = wire < 20 ? wire : wire+1;
            int count = words[index+1], size = words[index+2];
            if ((uint)t >= tables.Length || (id < 16 && wire != id) ||
                count < 0 || count > 32767 || size != Widths[t] || words[index+3] != pos*4 ||
                count * size > words.Length-pos) throw new InvalidDataException("Inconsistent table " + wire);
            var rows = tables[t] = new int[count][];
            for (int r = 0; r < count; r++,pos+=size) rows[r] = words.Slice(pos,size).ToArray();
        }
        if (pos != words.Length || tables[Actions].Length == 0)
            throw new InvalidDataException("Unexpected payload size or empty action set");
        tables[Ahead] = [SummarizeRoute()];
        if (global[19] == 1 && global[0] != 1)
            tables[Nodes] = tables[Edges] = tables[Route] = tables[PubNode] = Array.Empty<int[]>();
        for (int j = 0; j < tables[Actions].Length; j++)
        {
            int[] a = tables[Actions][j];
            if ((uint)a[1] < 4) seatsWithActions[a[1]] = true;
            if (a[2]>=0 && a[4]>=0) targets.TryAdd((a[2], a[3], a[4]),j);
        }
    }

    private int[] SummarizeRoute()
    {
        int[] summary = new int[30];
        Array.Fill(summary,-1,8,21);
        foreach (var route in tables[Route])
        {
            int[] node = tables[Nodes][route[0]];
            int point = Array.IndexOf(PointIds,node[2]);
            if (point >= 0) summary[1+point]++;
            if ((node[5]&6)!=0) summary[7]++;
            if ((node[5]&1)!=0) summary[29]++;
            if (route[1]>=0 && (summary[8]<0 || route[1]<summary[8])) summary[8]=route[1];
            for (int j=2; j<12; j++)
            {
                int p=9+2*(j-2), x=route[j];
                if (x>=0 && (summary[p]<0 || x<summary[p])) summary[p]=x;
                summary[p+1]=summary[0]==0 ? x : x==-1 || summary[p+1]==-1 ? -1 : Math.Max(x,summary[p+1]);
            }
            summary[0]++;
        }
        return summary;
    }

    private static int Resolve(int[] offsets,int[] limits,int category,int id) =>
        (uint)category < limits.Length && id>0 && id<limits[category] ? offsets[category]+id : 0;
    private static int Lookup(int[] desc,int id) => (uint)id < desc[1] ? desc[0]+id : 0;
    private int Ref(int table,int row) =>
        (uint)table<16 && origin[table]>=0 && (uint)row<tables[table].Length ? origin[table]+row : -1;
    private static void EncodeColumns(ReadOnlySpan<int> source, Span<float> dest, int[] cols)
    {
        for (int j=0; j<cols.Length; j++) dest[j] = Math.Clamp(source[cols[j]],short.MinValue,short.MaxValue);
    }

    private void Derive(int t,int index,int[] x,Span<float> y,Span<float> rel)
    {
        switch (t)
        {
            case Seats:
                int seat=x[0];
                y[SEAT_acts]=(seatsWithActions[index]?1:0) | (global[52+seat]<<1) | (global[56+seat]<<5);
                rel[1]=Ref(Creatures,x[2]);
                break;
            case Cards:
                y[CARD_static]=(uint)x[4]<Card[1] ?
                    Card[0]+x[4]*Card[2]+Math.Clamp(x[5],0,Card[2]-1) : 0;
                y[CARD_pile]=x[0]==7 ? x[23] : 0;
                y[CARD_group]=x[0]==8 ? x[23] : -1;
                rel[1]=Ref(Cards,x[22]);
                break;
            case Creatures:
                y[CREATURE_model]=Resolve(creature_off,creature_rows,x[0],x[3]);
                y[CREATURE_static]=x[0]!=1 ? Lookup(Monster,x[3]) : 0;
                y[CREATURE_poison_lethal]=x[4]>0 && x[15]>=x[4] ? 1 : 0;
                break;
            case Relics: y[RELIC_static]=Lookup(Relic,x[3]); break;
            case Potions: y[POTION_static]=Lookup(Potion,x[3]); break;
            case Nodes: y[MAP_NODE_drow]=x[0]-global[13]; break;
            case Options:
                y[OPTION_key]=Resolve(opt_key_off,opt_key_rows,x[0],x[3]);
                y[OPTION_vote_count]=BitOperations.PopCount((uint)(x[4]>>7)&15);
                rel[1]=Ref(x[7],x[8]);
                break;
            case Powers:
                y[POWER_static]=Lookup(Power,x[1]);
                y[POWER_applier_kind]=(uint)x[5]<tables[Creatures].Length ? tables[Creatures][x[5]][0] : 0;
                rel[0]=Ref(Creatures,x[0]);
                rel[1]=Ref(Creatures,x[5]);
                break;
            case Intents: case Forecast: case Turn: case Foe: case PubFoe:
                rel[0]=Ref(Creatures,x[0]); break;
            case Route: case PubNode: rel[0]=Ref(Nodes,x[0]); break;
            case Ahead: case PubRun: case PubParent: rel[0]=0; break;
            case StructRef: case PubCard: rel[0]=Ref(x[0],x[1]); break;
            case PubCardExtra: rel[0]=Ref(Cards,x[0]); break;
            case Refs:
                y[REF_vocab]=Resolve(ref_off,ref_rows,x[2],x[3]);
                rel[0]=Ref(x[0],x[1]);
                rel[1]=Ref(x[4],x[5]);
                break;
            case Vars:
                if (x[2]>=0 && targets.TryGetValue((x[0],x[1],x[2]),out var action))
                    rel[0]=origin[Actions]+action;
                else
                {
                    rel[0]=Ref(x[0],x[1]);
                    if (structured && x[0]==Cards) rel[1]=Ref(Creatures,x[2]);
                }
                break;
            case Actions:
                rel[0]=Ref(x[2],x[3]);
                rel[1]=Ref(Creatures,x[4]);
                rel[2]=Ref(Seats,x[1]);
                if (x[2]==Options && tables[Options][x[3]] is [OptionKind_REST_OPTION, _, _, Mend, ..])
                    rel[1]=Ref(Seats,x[5]);
                break;
        }
    }
    private static int Align(int size,int step=64) => Math.Max(1,(size+step-1)/step)*step;
    private static T Mask(int real,int size,bool batch)
    {
        float[] data = new float[size];
        Array.Fill(data,1f,0,real);
        return T.Of(data,batch?[1,size]:[size]);
    }

    internal T[] Encode(CycleMemory memory,int previous)
    {
        Array.Fill(origin,-1);
        int total = 2;
        for (int j = 0; j < Table.Length; j++)
        {
            int t=Table[j];
            origin[t]=total;
            total+=tables[t].Length;
        }
        int nt=origin[Powers], nk=origin[Vars]-nt, nv=tables[Vars].Length, na=tables[Actions].Length;
        int tokens=Array.Find(Tokens,n => n>=nt);
        if (tokens==0) tokens=Align(nt);
        int kids=Align(nk), vars=Align(nv), actions=Align(na,8), edgeCount=tables[Edges].Length;
        int edges=Align(2*edgeCount), none=tokens+kids+vars+actions;
        if (total>32767 || tokens>4096 || actions>4096)
            throw new InvalidDataException("Observation exceeds actor limits");
        var types=new float[total];
        var data=new float[total*Width];
        var rel=new float[total*3];
        Array.Fill(rel,-1f);
        var dest=new float[total];
        var links=new float[edges*3];
        types[0]=1;
        types[1]=2;
        EncodeColumns(global,data,columns[1]);
        EncodeColumns(global,data.AsSpan(Width),columns[2]);
        data[GLOBAL_kind_sub]=global[0]*16+Math.Clamp(global[1],0,15);
        data[Width+DECISION_prompt_source]=Resolve(ref_off,ref_rows,global[25],global[26]);
        for (int j=0; j<Table.Length; j++)
        {
            int t=Table[j], entity=Entity[j];
            for (int index=0; index<tables[t].Length; index++)
            {
                int p=origin[t]+index;
                types[p]=entity;
                var raw=data.AsSpan(p*Width,Width);
                EncodeColumns(tables[t][index],raw,columns[entity]);
                Derive(t,index,tables[t][index],raw,rel.AsSpan(p*3,3));
            }
        }
        for (int i=0; i<total; i++)
            dest[i]=i<nt ? i : i<origin[Vars] ? tokens+i-nt :
                i<origin[Actions] ? tokens+kids+i-origin[Vars] : tokens+kids+vars+i-origin[Actions];
        for (int i=0; i<rel.Length; i++) rel[i]=rel[i]<0 ? none : dest[(int)rel[i]];
        for (int i=0; i<edges; i++)
        {
            int p=3*i;
            if (i>=2*edgeCount) { links[p]=links[p+1]=none; continue; }
            int[] link=tables[Edges][i%edgeCount];
            int reverse=i<edgeCount ? 0:1;
            links[p]=Ref(Nodes,link[reverse]);
            links[p+1]=Ref(Nodes,link[1-reverse]);
            links[p+2]=reverse;
        }
        float[] cond=[global[6], global[2], 0, 0, 0, 0];
        for (int j=0; j<Math.Min(4,tables[Seats].Length); j++) cond[2+j]=tables[Seats][j][1];
        var history = new float[197];
        memory.Observe(this,previous,history,types,data,rel,links,cond);
        return [T.Of(types,total),T.Of(data,total,Width),T.Of(rel,total,3),T.Of(dest,total),T.Of(links,edges,3),
            Mask(nt,tokens,true),Mask(na,actions,true),Mask(nk,kids,false),Mask(nv,vars,false),
            T.Of(cond,1,6),T.Of(history,1,197)];
    }
}
