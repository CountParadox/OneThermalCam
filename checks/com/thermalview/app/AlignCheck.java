package com.thermalview.app;
import java.util.*;
public class AlignCheck {
    // random scene of rectangles and discs; unrelated heat and brightness per object
    static double[][] objs(Random r,int n){ double[][] o=new double[n][]; for(int i=0;i<n;i++) o[i]=new double[]{r.nextDouble()*1.4-.2,r.nextDouble()*1.4-.2,.04+r.nextDouble()*.18,.04+r.nextDouble()*.18,r.nextInt(2),r.nextGaussian()*6,r.nextDouble()*200}; return o; }
    static double at(double[][] o,double u,double v,int k,double bg){ double val=bg; for(double[] p:o){ double a=(u-p[0])/p[2],b=(v-p[1])/p[3]; if(p[4]>0?a*a+b*b<1:Math.abs(a)<1&&Math.abs(b)<1) val=p[k]+(k==5?22:0);} return val; }
    static float[] heat(double[][] o,Random r,double noise){ float[] t=new float[19200]; for(int y=0;y<120;y++)for(int x=0;x<160;x++){ double s=0; for(int j=0;j<3;j++)for(int i=0;i<3;i++) s+=at(o,(x+(i+.5)/3)/160,(y+(j+.5)/3)/120,5,22); t[y*160+x]=(float)(s/9+r.nextGaussian()*noise);} return t; }
    static int[] light(double[][] o,Random r,double ax,double ay,double z){ int[] l=new int[320*240]; for(int y=0;y<240;y++)for(int x=0;x<320;x++){ double u=((x+.5)/320-.5)*z+.5+ax,v=((y+.5)/240-.5)*z+.5+ay; double tex=12*Math.sin(u*150+v*60); l[y*320+x]=(int)Math.max(0,Math.min(255,at(o,u,v,6,90)+tex+r.nextGaussian()*6)); } return l; }
    static String one(int k){ Random r=new Random(100+k); Aligner al=new Aligner(); double[][] o=objs(r,14); double z=.9+r.nextDouble()*.35,bx=r.nextGaussian()*.03,by=r.nextGaussian()*.03,dx=(r.nextDouble()-.5)*.1,dy=(r.nextDouble()-.5)*.1;
        float[] t=heat(o,r,.08); int[] l=light(o,r,bx+dx,by+dy,z); String out="";
        if(al.load(t,160,120,l,320,240)){ long s=System.nanoTime(); boolean ok=al.track((float)bx,(float)by,(float)z); double ms=(System.nanoTime()-s)/1e6; double e=Math.hypot((al.x-bx-dx)*160,(al.y-by-dy)*120);
            out+=(ok?(e<2?"trackRight ":String.format("trackWRONG(%.1fpx,conf%.1f) ",e,al.confidence)):"trackUnsure ")+String.format("%.0fms ",ms);
            s=System.nanoTime(); ok=al.fit(); out+=String.format("good=%.1f ",al.confidence); ms=(System.nanoTime()-s)/1e6; e=Math.hypot((al.x-bx-dx)*160,(al.y-by-dy)*120);
            out+=(ok?(e<2.5&&Math.abs(al.zoom-z)<.04?"fitRight ":String.format("fitWRONG(%.1fpx,zoom%+.2f) ",e,al.zoom-z)):"fitUnsure ")+String.format("%.0fms ",ms); } else out+="tooFewEdges ";
        int[] other=light(objs(r,14),r,0,0,1); if(al.load(t,160,120,other,320,240)) { out+=al.track(0,0,1)?"unrelTrackACCEPTED ":"unrelTrackOk "; out+=al.fit()?"unrelFitACCEPTED":"unrelFitOk"; } return out; }
    public static void main(String[] a){ List<String> r=java.util.stream.IntStream.range(0,96).parallel().mapToObj(AlignCheck::one).toList(); for(String key:new String[]{"good=","bad="}){ double[] v=r.stream().flatMap(x->Arrays.stream(x.split(" "))).filter(x->x.startsWith(key)).mapToDouble(x->Double.parseDouble(x.substring(key.length()))).sorted().toArray(); System.out.println(key+" "+Arrays.toString(v)); } r.stream().filter(x->x.contains("WRONG")).forEach(System.out::println); System.out.println("timing, last: "+r.get(95));
        Map<String,Integer> c=new TreeMap<>(); for(String s:r) for(String w:s.split(" ")) if(!w.isEmpty()&&!w.endsWith("ms")&&!w.contains("=")) c.merge(w.replaceAll("\\(.*",""),1,Integer::sum); System.out.println(c); } }
