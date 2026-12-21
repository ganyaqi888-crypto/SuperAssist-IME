#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace SuperAssist;

// Fixed version 8-L QR for the compact Android offer. Byte mode, mask 0, 2 blocks of 97+24 bytes.
// A few spare bytes are retained for the mode/count and terminator. No network calls or temporary images.
internal static class PairingGrid
{
    public const int N = 49;
    public static bool[,] Encode(string uri)
    {
        var bytes = Encoding.ASCII.GetBytes(uri);
        if (bytes.Length > 192) throw new ArgumentException(nameof(uri));
        var bits = new List<bool>();
        void Put(int value,int width)
        {
            for (var i=width-1;i>=0;i--) bits.Add((value & (1<<i))!=0);
        }
        Put(4,4);
        Put(bytes.Length,8);
        foreach(var b in bytes) Put(b,8);
        Put(0,4);
        for(bool even=true;bits.Count<194*8;even=!even) Put(even ? 0xec : 0x11,8);
        var a = new byte[97];
        var b2 = new byte[97];
        for(var i=0;i<bits.Count;i++) if(bits[i]) (i<776?a:b2)[(i/8)%97] |= (byte)(128>>(i%8));
        bits.Clear();
        for(var i=0;i<97;i++) { Put(a[i],8); Put(b2[i],8); }
        var r1=Parity(a);
        var r2=Parity(b2);
        for(var i=0;i<24;i++) { Put(r1[i],8);Put(r2[i],8); }
        var m=new bool[N,N];
        var reserved=new bool[N,N];
        void Mark(int x,int y,bool value)
        {
            if (x<0||x>=N||y<0||y>=N) return;
            reserved[x,y]=true;
            m[x,y]=value;
        }
        for(int i=0;i<N;i++) {Mark(6,i,i%2==0);Mark(i,6,i%2==0);}
        void Square(int x,int y,int size)
        {
            for(int i=-size;i<=size;i++)
                for(int j=-size;j<=size;j++)
                {
                    int d=Math.Max(Math.Abs(i),Math.Abs(j));
                    Mark(x+i,y+j,size==4 ? d<=1 || d==3 : d!=1);
                }
        }
        Square(3,3,4); Square(N-4,3,4); Square(3,N-4,4);
        foreach(int x in new[]{6,24,42})
            foreach(int y in new[]{6,24,42})
                if(x==24 || y==24 || x==42 && y==42) Square(x,y,2);
        // Version and format constants for 8-L, mask 0.
        for(int i=0;i<18;i++)
        {
            bool on=(0x085bc&(1<<i))!=0;
            int x=N-11+i%3,y=i/3;
            Mark(x,y,on); Mark(y,x,on);
        }
        for(int i=0;i<15;i++)
        {
            bool on=(0x77c4&(1<<i))!=0;
            if(i<8) Mark(8,i+(i>=6?1:0),on);
            else Mark(14-i+(i==8?1:0),8,on);
            if(i<8) Mark(N-1-i,8,on);
            else Mark(8,N-15+i,on);
        }
        Mark(8,N-8,true);
        int index=0;
        bool up=true;
        for(int right=N-1;right>0;right-=2)
        {
            if(right==6)right--;
            for(int i=0;i<N;i++)
                for(int j=0;j<2;j++)
                {
                    int x=right-j,y=up?N-1-i:i;
                    if(!reserved[x,y])m[x,y]=bits[index++] ^ ((x+y)%2==0);
                }
            up=!up;
        }
        if(index!=bits.Count)throw new InvalidOperationException();
        return m;
    }

    private static byte[] Parity(byte[] data)
    {
        static int Mul(int a,int b)
        {
            int result=0;
            while (b!=0)
            {
                if ((b&1)!=0)result^=a;
                a<<=1;
                if ((a&256)!=0)a^=0x11d;
                b>>=1;
            }
            return result;
        }
        int[] generator=new int[25];
        generator[0]=1;
        for(int i=0,power=1;i<24;i++,power=Mul(power,2))
            for(int j=i+1;j>=1;j--) generator[j]^=Mul(generator[j-1],power);
        byte[] outBytes=new byte[24];
        foreach(byte value in data)
        {
            int top=value^outBytes[0];
            for(int j=0;j<24;j++)
                outBytes[j]=(byte)((j==23?0:outBytes[j+1])^Mul(top,generator[j+1]));
        }
        return outBytes;
    }
}
