package com.thermalview.app;
import java.awt.*; import java.awt.image.BufferedImage; import java.nio.*; import java.util.*;
public class Check {
    static void ok(boolean b, String s) { System.out.println((b ? "PASS " : "FAIL ") + s); if (!b) System.exitCode = 1; }
    static class System { static java.io.PrintStream out = java.lang.System.out; static int exitCode; }
    static int[] scene(int w, int h) {
        int[] r = new int[w*h]; Random q = new Random(1);
        for (int y=0;y<h;y++) for (int x=0;x<w;x++) { double u=x*160.0/w, v=y*120.0/h, a=Math.hypot(u-60,v-70), c=Math.hypot(u-125,v-30);
            r[y*w+x]=(int)(2980+v*.4+420*Math.exp(-a*a/350)-160*Math.exp(-c*c/200)+q.nextGaussian()*2); } return r; }
    static byte[] frame(int[] raw, int w, int h, String st) {
        int packs=h*w/80, th=packs*164; byte[] s=st.getBytes(); byte[] jpg=new byte[5000];
        ByteBuffer b=ByteBuffer.allocate(28+th+jpg.length+s.length).order(ByteOrder.LITTLE_ENDIAN);
        b.putInt(0x0000BEEF).putInt(0).putInt(th+jpg.length+s.length).putInt(th).putInt(jpg.length).putInt(s.length).putInt(0);
        for (int p=0;p<packs;p++){ b.putInt(0xDEADDEAD); for(int i=0;i<80;i++) b.putShort((short)raw[p*80+i]); }
        b.put(jpg).put(s); return b.array(); }
    static void send(FrameParser p, byte[] f, int chunk) { for (int o=0;o<f.length;o+=chunk) { byte[] c=Arrays.copyOfRange(f,o,Math.min(f.length,o+chunk)); p.feed(c,c.length);} }
    public static void main(String[] a) throws Exception {
        java.util.List<FrameParser.Frame> got=new ArrayList<>(); FrameParser p=new FrameParser(got::add);
        int[] big=scene(160,120), small=scene(80,60); String live="{\"shutterState\":\"ON\"}", ffc="{\"shutterState\":\"FFC\"}";
        for (int chunk : new int[]{131072,16384,512,3,1}) { got.clear(); p.reset(); byte[] f=frame(big,160,120,live); send(p,f,chunk); send(p,f,chunk);
            ok(got.size()==2 && Arrays.equals(got.get(1).raw,big) && got.get(0).jpeg.length==5000, "160x120, chunk size "+chunk+" -> "+got.size()+" frames"); }
        got.clear(); p.reset(); send(p,frame(small,80,60,ffc),16384); ok(got.size()==1&&got.get(0).width==80&&Arrays.equals(got.get(0).raw,small)&&got.get(0).calibrating,"80x60 and calibration flag");
        got.clear(); p.reset(); byte[] junk=new byte[777]; new Random(2).nextBytes(junk); p.feed(junk,777); send(p,frame(big,160,120,live),16384); ok(got.size()==1,"recovers after junk");
        got.clear(); p.reset(); byte[] f=frame(big,160,120,live); p.feed(Arrays.copyOf(f,20000),20000); send(p,f,16384); ok(got.size()==1&&Arrays.equals(got.get(0).raw,big),"recovers after a cut-off frame");
        got.clear(); p.reset(); byte[] bad=frame(big,160,120,live); Arrays.fill(bad,8,24,(byte)0xFF); send(p,bad,16384); send(p,f,16384); ok(got.size()==1,"survives a corrupt header");
        ThermalMath m=new ThermalMath(.95,0); boolean mono=true; for(int i=1;i<16384;i++) if(m.celsius(i)<m.celsius(i-1)) mono=false;
        ok(mono,"hotter counts never read colder"); for(int r:new int[]{2800,3000,3200,3500,4000}) System.out.printf("  raw %d = %.1f C%n",r,m.celsius(r));
        float[] t=new float[big.length]; for(int i=0;i<t.length;i++) t[i]=m.celsius(big[i]);
        Renderer r=new Renderer(); for(int i=0;i<200;i++) r.render(t,160,120,Palettes.table(0),null);
        long s=java.lang.System.nanoTime(); for(int i=0;i<100;i++) r.render(t,160,120,Palettes.table(0),null);
        System.out.printf("  render %.2f ms on this PC, range %.1f to %.1f%n",(java.lang.System.nanoTime()-s)/1e8,r.lo,r.hi);
        int n=Palettes.NAMES.length; BufferedImage out=new BufferedImage(5*250,3*215,1); Graphics2D g=out.createGraphics(); g.setRenderingHint(RenderingHints.KEY_INTERPOLATION,RenderingHints.VALUE_INTERPOLATION_BILINEAR);
        for(int i=0;i<n;i++){ r.render(t,160,120,Palettes.table(i),null); BufferedImage im=new BufferedImage(640,480,1); im.setRGB(0,0,640,480,r.pixels,0,640); int x=i%5*250,y=i/5*215; g.drawImage(im,x+5,y+20,240,180,null); g.setColor(Color.WHITE); g.drawString(Palettes.NAMES[i],x+6,y+14);} 
        javax.imageio.ImageIO.write(out,"png",new java.io.File(a[0])); java.lang.System.exit(System.exitCode); } }
