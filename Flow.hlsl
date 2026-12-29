cbuffer Control: register(b0) { float4 rect; float clockTime; float strength; float2 reserved; float zoom; float phase; }
Texture2D<float4> A:register(t0), B:register(t1), V:register(t2);
SamplerState lin:register(s0);
struct Input {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;};
Input Vertex(uint n:SV_VertexID){
    Input o;o.uv=float2((n<<1)&2,n&2);
    o.pos=float4(o.uv*float2(2,-2)+float2(-1,1),0,1);return o;
}
float4 Copy(Input i):SV_TARGET{return float4(A.SampleLevel(lin,rect.xy+i.uv*rect.zw,0).rgb,1);}
float4 Reduce(Input i):SV_TARGET{
    float2 u=rect.xy+i.uv*rect.zw,d=float2(clockTime,strength);
    float2 q=d*float2(1,-1);
    return .25*(A.SampleLevel(lin,u+d,0)+A.SampleLevel(lin,u-d,0)
               +A.SampleLevel(lin,u+q,0)+A.SampleLevel(lin,u-q,0));
}
float Y(float3 rgb){return dot(rgb,float3(.299,.587,.114));}
// Follow the local edge, not its normal. Limit smoothing on flat areas and text.
float4 Edge(Input i):SV_TARGET{
    float2 u=i.uv,p=rect.xy;
    float3 c=A.SampleLevel(lin,u,0).rgb;
    float3 c0=A.SampleLevel(lin,u-p*.62,0).rgb;
    float3 c1=A.SampleLevel(lin,u+p*float2(.62,-.62),0).rgb;
    float3 c2=A.SampleLevel(lin,u+p*float2(-.62,.62),0).rgb;
    float3 c3=A.SampleLevel(lin,u+p*.62,0).rgb;
    float nw=Y(c0),ne=Y(c1),sw=Y(c2),se=Y(c3);
    float2 tangent=float2(nw+ne-sw-se,ne+se-nw-sw);
    float peak=max(abs(tangent.x),abs(tangent.y));
    float2 delta=p*tangent*(.92/max(.04,peak));
    float3 along=(A.SampleLevel(lin,u+delta,0).rgb+A.SampleLevel(lin,u-delta,0).rgb)*.5;
    float amount=.68*smoothstep(.07,.38,peak)*(1-.65*smoothstep(.16,.42,abs(Y(c-along))));
    float3 result=lerp(c,along,amount);
    // Narrow alternating lines have weak gradients at their peaks. Treat them
    // separately so diagonals do not need a broad full-frame blur.
    float residual=abs(Y(c)-.25*(nw+ne+sw+se));
    float thin=smoothstep(.04,.28,residual)*(1-smoothstep(.12,.58,peak));
    float3 nearPair=(c0+c1+c2+c3)*.25;
    return float4(lerp(result,nearPair,thin*.22),1);
}
float Luma(Input i):SV_TARGET{
    float2 u=i.uv;float2 d=rect.xy;
    float3 c=A.SampleLevel(lin,u+d,0).rgb+A.SampleLevel(lin,u-d,0).rgb+
       A.SampleLevel(lin,u+d*float2(-1,1),0).rgb+A.SampleLevel(lin,u+d*float2(1,-1),0).rgb;
    return dot(c,float3(.299,.587,.114))*.25;
}
float2 cameraShift(float2 uv){
    float2 r=uv-.5;
    return rect.xy+(strength*rect.x*r.x+zoom)*r;
}
// Vectors are expressed in UV units, centered on the output time.
float cost(float2 u,float2 delta,float2 pixel){
    float err=0;
    [unroll]for(int y=-1;y<=1;++y)[unroll]for(int x=-1;x<=1;++x){
        float2 p=u+float2(x,y)*pixel*1.65;
        err+=abs(A.SampleLevel(lin,p-delta*.5,0).r-B.SampleLevel(lin,p+delta*.5,0).r);
    }
    return err*(1./9.);
}
void tryVec(float2 u,float2 v,float2 px,float2 prior,inout float best,inout float2 dir){
    float e=cost(u,v*px,px)+dot(abs(v-prior),float2(.0009,.0009));
    if(e<best){best=e;dir=v;}
}
float4 Estimate(Input i):SV_TARGET{
    float2 px=1./float2(160,90);float2 u=i.uv;
    float best=cost(u,0,px);float2 dir=0;
    [loop]for(int y=-2;y<=2;y++)[loop]for(int x=-3;x<=3;x++)tryVec(u,float2(x,y)*2,px,0,best,dir);
    float2 base=dir;
    [loop]for(int j=-1;j<=1;j++)[loop]for(int k=-1;k<=1;k++)tryVec(u,base+float2(k,j),px,0,best,dir);
    if(rect.z>.05)tryVec(u,cameraShift(u)/px,px,cameraShift(u)/px,best,dir);
    return float4(dir*px,1-smoothstep(.04,.18,best),1);
}
float4 Refine(Input i):SV_TARGET{
    float2 px=1./float2(320,180);float2 u=i.uv;
    float2 prior=round(V.SampleLevel(lin,u,0).xy/px);
    float2 dir=0;
    float still=cost(u,0,px);float best=still;
    [unroll]for(int a=0;a<4;a++){
        float2 t=float2(a&1,a>>1)-.5;
        float2 neighbour=round(V.SampleLevel(lin,u+t/float2(40,23),0).xy/px);
        tryVec(u,neighbour,px,prior,best,dir);
    }
    tryVec(u,prior,px,prior,best,dir);
    if(rect.z>.05)tryVec(u,round(cameraShift(u)/px),px,cameraShift(u)/px,best,dir);
    float2 base=dir;
    [loop]for(int y=-1;y<=1;y++)[loop]for(int x=-1;x<=1;x++)tryVec(u,base+float2(x,y),px,prior,best,dir);
    float2 center=dir;
    [unroll]for(int q=0;q<4;q++){
        float2 d=q<2?float2(q-.5,0):float2(0,q-2.5);
        tryVec(u,center+d,px,prior,best,dir);
    }
    return float4(dir*px,1-smoothstep(.04,.18,best),smoothstep(.002,.016,still-best));
}
float2 median3(float2 a,float2 b,float2 c){return max(min(a,b),min(max(a,b),c));}
float4 Consensus(Input i):SV_TARGET{
    float2 u=i.uv,px=1./float2(320,180);
    float2 h=float2(1./80,0),v=float2(0,1./45);
    float4 center=V.SampleLevel(lin,u,0);
    float2 lr=median3(center.xy,V.SampleLevel(lin,u-h,0).xy,V.SampleLevel(lin,u+h,0).xy);
    float2 tb=median3(center.xy,V.SampleLevel(lin,u-v,0).xy,V.SampleLevel(lin,u+v,0).xy);
    float2 consensus=(lr+tb)*.5;
    float2 dir=center.xy/px;
    float best=cost(u,center.xy,px)+.002;
    tryVec(u,consensus/px,px,consensus/px,best,dir);
    // At 720p each 1/4 analysis texel represents a single source pixel.
    float2 base=dir;
    [unroll]for(int k=0;k<4;k++){
        float2 offset=k<2?float2(k-.5,0):float2(0,k-2.5);
        tryVec(u,base+offset*.5,px,base,best,dir);
    }
    return float4(dir*px,1-smoothstep(.045,.19,best),center.w);
}
static const float2 unit=1./float2(1280,720);
float diffRGB(float3 a,float3 b){return dot(abs(a-b),float3(.28,.55,.17));}
float patchError(float2 u,float2 shift){
    float2 d=shift*unit*.5;
    float err=0;
    const float2 taps[7]={float2(0,0),float2(-3,1),float2(2,3),float2(3,-2),
                          float2(-2,-3),float2(-1,4),float2(4,1)};
    [unroll]for(int j=0;j<7;j++){
        float2 p=u+taps[j]*unit;
        err+=min(.32,diffRGB(A.SampleLevel(lin,p-d,0).rgb,B.SampleLevel(lin,p+d,0).rgb));
    }
    return err/7.;
}
void testShift(float2 u,float2 candidate,float2 base,float2 pan,inout float score,inout float2 dir){
    float2 db=abs(candidate-base),dp=abs(candidate-pan);
    float e=patchError(u,candidate)+.00085*min(10.,db.x+db.y)+rect.z*.0015*min(10.,dp.x+dp.y);
    if(e<score){score=e;dir=candidate;}
}
// Search across horizontal parallax for the same contrast boundary on
// both sides of the target instant. Reject low-contrast or mismatched edges.
float4 edgeVector(float2 u,float2 pan){
    float best=0;
    float2 winner=0;
    float2 h=float2(7.,0)*unit;
    float2 step=pan/max(1.,abs(pan.x))*6.;
    int count=min(34,(int)ceil(abs(pan.x)*1.85/6.));
    [loop]for(int k=-3;k<=count;k++){
        float2 delta=step*k;
        float2 d=.5*delta*unit;
        float3 l=A.SampleLevel(lin,u-d-h,0).rgb;
        float3 r=A.SampleLevel(lin,u-d+h,0).rgb;
        float3 s=B.SampleLevel(lin,u+d-h,0).rgb;
        float3 t=B.SampleLevel(lin,u+d+h,0).rgb;
        float edge=min(diffRGB(l,r),diffRGB(s,t));
        float e=diffRGB(l,s)+diffRGB(r,t);
        float score=edge-e*1.35-.0012*min(45.,abs(delta.x-pan.x));
        [branch]if(score>max(best,.08)){
            float3 a=A.SampleLevel(lin,u-d,0).rgb;
            float3 b=B.SampleLevel(lin,u+d,0).rgb;
            score-=.62*diffRGB(a,b);
            if(score>best){best=score;winner=delta;}
        }
    }
    return float4(winner*unit,smoothstep(.115,.32,best),0);
}
// A second pass uses original RGB samples at 8x8 spacing. Competing motions
// at object boundaries are tested separately before a direction is chosen.
float4 Detail(Input i):SV_TARGET{
    float2 u=i.uv;
    float2 base=round(V.SampleLevel(lin,u,0).xy/unit);
    float2 pan=round(cameraShift(u)/unit);
    float still=patchError(u,0);
    float2 dir=0;
    float best=still+.0008;
    testShift(u,base,base,pan,best,dir);
    if(rect.z>.04)testShift(u,pan,base,pan,best,dir);
    [loop]for(int j=0;j<4;j++){
        float2 offset=float2(j&1,j>>1)-.5;
        float2 pos=(floor(u*float2(80,45)+offset)+.5)/float2(80,45);
        float2 local=round(V.SampleLevel(lin,pos,0).xy/unit);
        testShift(u,local,base,pan,best,dir);
    }
    float2 start=dir;
    [loop]for(int k=0;k<4;k++){
        float2 off=k<2?float2(k*2-1,0):float2(0,k*2-5);
        testShift(u,start+off,base,pan,best,dir);
    }
    if(best>.009 && max(abs(dir.x),abs(dir.y))<8.){
        float2 anchor=dir;
        [loop]for(int j=0;j<4;j++){
            float2 off=float2(j&1,j>>1)-.5;
            testShift(u,anchor+off,anchor,pan,best,dir);
        }
    }
    [branch]if(reserved.y>.5&&abs(pan.x)>12&&rect.z>.15){
        float4 edge=edgeVector(u,pan);
        if(edge.z>.51)return float4(edge.xy,1.,1.+edge.z);
    }
    return float4(dir*unit,1-smoothstep(.05,.21,best),smoothstep(.004,.045,still-best));
}
// Estimate neighborhood support at the vector grid resolution. Store weighted
// displacement so an outlier cannot bend a legitimate edge when upsampled.
float4 Stabilize(Input i):SV_TARGET{
    float2 u=i.uv;
    float2 stepUV=1./(rect.w>.5?float2(160,90):float2(40,23));
    float4 c=V.SampleLevel(lin,u,0);
    float2 v=c.xy/unit;
    float tolerance=2.1+min(4.5,length(v)*.065);
    float2 sum=0;
    float weight=0,activity=0;
    [unroll]for(int y=-1;y<=1;y++)[unroll]for(int x=-1;x<=1;x++){
        float2 p=u+float2(x,y)*stepUV;
        float4 n=V.SampleLevel(lin,p,0);
        float2 d=n.xy/unit-v;
        float agree=1-smoothstep(.35,2.4,dot(d,d)/(tolerance*tolerance));
        float w=agree*n.z;
        sum+=n.xy*w;
        weight+=w;
        activity+=smoothstep(.012,.085,abs(A.SampleLevel(lin,p,0).r-B.SampleLevel(lin,p,0).r));
    }
    float support=smoothstep(2.4,7.4,weight)*c.z;
    support=max(support,saturate(c.w-1.)*smoothstep(1.05,2.4,weight));
    float2 flow=lerp(c.xy,sum/max(weight,.001),.62);
    // Propagate a coherent vertical boundary to neighboring cells. This
    // provides coverage even when the object interior has no texture.
    [branch]if(reserved.y>.5&&rect.w>.5&&abs(rect.x)>.009){
        float pick=.32;
        float2 candidate=0;
        [unroll]for(int k=-3;k<=3;k++){
            float2 t=u+float2(k,0)*stepUV;
            float4 center=V.SampleLevel(lin,t,0);
            float4 above=V.SampleLevel(lin,t-float2(0,stepUV.y),0);
            float4 below=V.SampleLevel(lin,t+float2(0,stepUV.y),0);
            float l=saturate(above.w-1.)*(1-smoothstep(3.,10.,abs(center.x-above.x)/unit.x));
            float r=saturate(below.w-1.)*(1-smoothstep(3.,10.,abs(center.x-below.x)/unit.x));
            float score=saturate(center.w-1.)*(l+r)*(.72-.105*abs(k));
            if(score>pick){
                pick=score;
                candidate=(center.xy+l*above.xy+r*below.xy)/(1+l+r);
            }
        }
        float2 pan=cameraShift(u);
        float speed=abs(candidate.x)/max(.001,abs(pan.x));
        float center=(1-smoothstep(.082,.154,abs(u.x-.5)))*smoothstep(.4,.6,u.y);
        if(pick>.32&&(speed>1.10||center<.35))return float4(candidate,1.,-min(1.,pick*1.8));
    }
    return float4(flow*support,support,activity/9.);
}
float inside(float2 u){float2 edge=min(u,1-u)/unit;return saturate(min(edge.x,edge.y)*.25);}
// Coordinates are relative to the 16:9 video, excluding letterboxing. Feather
// outside the UI. A source sample coming from a protected region must not
// reappear to the side of it when the camera turns.
float uiRegion(float2 u){
    float map=(1-smoothstep(.183,.197,u.x))*smoothstep(.787,.801,u.y);
    float bars=(1-smoothstep(.144,.157,u.x))*(1-smoothstep(.058,.071,u.y));
    return max(map,bars)*reserved.x;
}
float3 warpPair(float2 u,float2 delta,out float residual){
    float2 ua=u-delta*phase,ub=u+delta*(1-phase);
    float3 a=A.SampleLevel(lin,ua,0).rgb,b=B.SampleLevel(lin,ub,0).rgb;
    float wa=inside(ua)*(1-uiRegion(ua)),wb=inside(ub)*(1-uiRegion(ub));
    residual=diffRGB(a,b)*min(wa,wb);
    wa*=1-phase;wb*=phase;
    return lerp(a,b,(wb+.00005)/(wa+wb+.0001));
}
float4 Middle(Input i):SV_TARGET{
    float2 u=i.uv;
    float3 p=A.SampleLevel(lin,u,0).rgb,q=B.SampleLevel(lin,u,0).rgb;
    float hud=uiRegion(u);
    float3 overlay=phase<.5?p:q;
    [branch]if(hud>.999)return float4(overlay,1);
    float change=diffRGB(p,q);
    float3 still=lerp(p,q,phase);
    float2 pan=cameraShift(u);
    float panTrust=smoothstep(.075,.52,rect.z);
    float error;
    float3 camera=warpPair(u,pan,error);
    // Test both ends of the camera path for a stationary obstruction.
    float2 fromA=u-pan*phase,fromB=u+pan*(1-phase);
    float3 a=A.SampleLevel(lin,fromA,0).rgb,b=B.SampleLevel(lin,fromB,0).rgb;
    float da=diffRGB(a,B.SampleLevel(lin,fromA,0).rgb);
    float db=diffRGB(A.SampleLevel(lin,fromB,0).rgb,b);
    float focus=(1-smoothstep(.115,.195,abs(u.x-.5)))*smoothstep(.31,.52,u.y);
    focus*=reserved.x*smoothstep(12.,38.,length(pan/unit));
    float camWeight=panTrust*(1-.82*smoothstep(.045,.245,error-change));
    // The fallback is one continuous translation; no lookup by nearest tile.
    float3 fallback=lerp(still,camera,camWeight);
    float unchanged=1-smoothstep(.003,.042,change);
    if(clockTime>.5){
        float lockHUD=unchanged*smoothstep(.05,.24,diffRGB(still,camera));
        return float4(lerp(lerp(fallback,still,lockHUD),overlay,hud),1);
    }
    float4 v=V.SampleLevel(lin,u,0);
    float2 local=v.xy/max(v.z,.08);
    // Flow is estimated at the midpoint. Sample it where this output
    // pixel would have been at that time, even on a three-tick interval.
    [branch]if(abs(phase-.5)>.01){
        float4 atMid=V.SampleLevel(lin,u+(.5-phase)*local,0);
        v=atMid;local=v.xy/max(v.z,.08);
    }
    float localError;
    float3 aligned=warpPair(u,local,localError);
    float fit=1-smoothstep(.035,.21,localError-min(change,lerp(change,error,panTrust)));
    float boundary=saturate(-v.w);
    float localWeight=smoothstep(.11,.82,v.z)*fit;
    float reliable=boundary*(1-smoothstep(.027,.11,localError));
    localWeight=max(localWeight,reliable);
    float3 color=lerp(fallback,aligned,localWeight);
    // Static foreground can project onto both sides of its stationary outline.
    // If a translated sample also stayed fixed there, suppress that echo.

    float obstruction=(1-smoothstep(.005,.04,min(da,db)))*smoothstep(.025,.16,error);
    float quiet=1-smoothstep(.08,.70,v.w);
    float lockHUD=unchanged*max(quiet,obstruction)*smoothstep(.009,.065,diffRGB(still,color));
    // A shifted foreground edge is suspect when both originals show
    // similar colors here but the synthesized pixel matches neither.
    float difference=min(diffRGB(color,p),diffRGB(color,q));
    float echo=smoothstep(.024,.095,difference)*(1-smoothstep(.045,.15,change));
    float conflict=smoothstep(.032,.15,max(error,localError));
    float seen=1-smoothstep(.018,.075,min(da,db));
    float match=1-smoothstep(.012,.065,error);
    float moving=smoothstep(.018,.075,max(da,db));
    float veto=1-match*moving*panTrust;
    float reject=focus*echo*max(conflict*seen,1-smoothstep(.024,.082,change))*veto;
    color=lerp(color,still,reject*(1-reliable));
    color=lerp(color,still,lockHUD*(1-reliable));
    [branch]if(reserved.y<.5)return float4(lerp(color,overlay,hud),1);
    // Opposite sides of an occlusion can project to one pixel. If both
    // unwarped inputs favor the same side, discard the unsupported echo.
    float split=smoothstep(.052,.185,error)*panTrust*smoothstep(8.,19.,abs(pan.x)/unit.x);
    float costA=diffRGB(a,still);
    float costB=diffRGB(b,still);
    float side=costA-costB;
    float evidence=smoothstep(.018,.11,abs(side))*(1-smoothstep(.035,.22,change));
    float3 visible=lerp(a,b,saturate(.5+side*9.));
    float3 safe=lerp(visible,still,1-smoothstep(.005,.062,change));
    float coverage=split*evidence*(1-localWeight*(1-smoothstep(.028,.12,localError)));
    coverage=max(coverage,focus*evidence*smoothstep(.045,.15,localError)*(1-reliable));
    color=lerp(color,safe,coverage*reserved.y*inside(fromA)*inside(fromB)*(1-max(uiRegion(fromA),uiRegion(fromB))));
    color=lerp(color,aligned,reliable);
    // When the camera moves past the character, a nearly stationary
    // foreground can appear again on the road between the legs. Require
    // temporal support at the original position before keeping this copy.
    float slow=1-smoothstep(.017,.085,change);
    float displaced=smoothstep(.06,.18,diffRGB(color,still));
    float disputed=smoothstep(.05,.17,max(error,localError));
    float silhouette=focus*slow*displaced*disputed*(1-reliable);
    color=lerp(color,still,silhouette*reserved.y);
    return float4(lerp(color,overlay,hud),1);
}
float hash(float n){return frac(sin(n*16.127+91.37)*4375.3);}
float4 Scene(Input i):SV_TARGET{
    float2 u=i.uv;float t=clockTime;
    float3 color=lerp(float3(.06,.12,.27),float3(1,.51,.36),saturate(u.y*1.6));
    float2 s=(u-float2(.71,.385))*float2(1.777,1);
    color=lerp(color,float3(1,.83,.50),1-smoothstep(.115,.118,length(s)));
    [unroll]for(int j=0;j<2;j++){
        float x=u.x*(19-j*6)+t*(.9+j*1.6);float k=floor(x);
        float h=.22+.29*hash(k+23*j)+j*.16;
        if(u.y>h&&frac(x)<.94){
            color=lerp(float3(.24,.23,.38),float3(.055,.105,.18),j);
            if(frac(x*6)<.47 && frac(u.y*57)<.46 && hash(k*50+floor(u.y*57))>.51)color+=float3(.57,.40,.22);
        }
    }
    if(u.y>.73)color=float3(.11,.145,.2);
    if(u.y>.78&&u.y<.793)color=float3(.42,.45,.53);
    if(u.y>.9&&u.y<.92&&frac(u.x*4+t*2.7)<.68)color=float3(.92,.74,.42);
    float x=frac(u.x*2.2+t*1.49);
    if(abs(x-.5)<.008&&u.y>.26&&u.y<.78)color=float3(.025,.045,.085);
    if(abs(x-.55)<.058&&abs(u.y-.26)<.007)color=float3(.02,.05,.07);
    if(abs(x-.59)<.022&&abs(u.y-.27)<.005)color=float3(1,.95,.77);
    return float4(color,1);
}



// Two YUY2 pixels per RGBA8 texel. HD video, BT.709 studio range.
float4 UsbColor(Input i):SV_TARGET{
    int2 p=int2(i.pos.xy);
    float4 pair=A.Load(int3(p.x>>1,p.y,0));
    float y=(((p.x&1)==0?pair.r:pair.b)*255.-16.)/219.;
    float2 chroma=(A.SampleLevel(lin,i.uv,0).ga*255.-128.)/224.;
    return float4(saturate(y+float3(1.5748*chroma.y,-.187324*chroma.x-.468124*chroma.y,1.8556*chroma.x)),1);
}



