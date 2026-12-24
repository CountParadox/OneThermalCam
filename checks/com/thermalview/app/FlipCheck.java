package com.thermalview.app;
public class FlipCheck { public static void main(String[] a){ int bad=0;
  for(int s=0;s<4;s++) for(int d=0;d<360;d++) for(boolean n:new boolean[]{false,true}){ int off=(d+90*s)%360, up=Math.min(off,360-off); boolean f=Flip.decide(d,s,n);
    if(up<45&&f||up>135&&!f||up>=45&&up<=135&&f!=n) bad++; }
  if(Flip.decide(-1,0,true)!=true||Flip.decide(-1,0,false)) bad++;
  System.out.println("flip check failures: "+bad); } }
