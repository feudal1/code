using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public static partial class CreateX1ProCase
    {
        // All coordinates are metres in the same device datum as the original case.
        // Coupons are built directly from the same latch geometry, not mesh crops.
        static double[] BuildSnap(SldWorks app, ModelDoc2 m, Feature plane, List<Feature> features,
            string kind, double w, double h, double d, double r, double c, double t, double b, double overlap, JObject args)
        {
            bool front=kind.EndsWith("front"), sample=kind.Contains("sample");
            bool reinforced=args?["reinforced"]?.Value<bool>()??false;
            bool ports=args?["portLayoutV4"]?.Value<bool>()??false;
            if(ports&&!reinforced)throw new ArgumentException("portLayoutV4 需要 reinforced=true");
            double[] intake=IntakeLayout(args,w,h);
            double upperClearY=h/2-.050;
            double gap=(args?["standOffMm"]?.Value<double>()??0)/1000;
            double frontT=reinforced?.003:.002, beamT=reinforced?.0014:.0012;
            double beamW=reinforced?.010:.008, rootR=reinforced?.0005:.0004;
            double cornerL=reinforced?.028:.022;
            double iw=w+2*c, ih=h+2*c, ir=r+c, ow=iw+2*t, oh=ih+2*t, outerR=ir+t;
            double rearTop=b+gap+d+.0002, faceBottom=rearTop+.0002, faceTop=faceBottom+frontT;
            double toothBottom=b+.003, toothTop=toothBottom+.0016;
            double beamInner=oh/2+.0005, beamOuter=beamInner+beamT, toothInner=oh/2-.0005;
            double[] centers=sample?new[]{0.0}:new[]{-ow/2+.012,ow/2-.012};
            int[] sides=sample?new[]{1}:new[]{-1,1};
            var sites=new List<double[]>();
            if(ports&&!sample)
            {
                foreach(double x in centers)sites.Add(new[]{x,-oh/2,0.0,-1.0});
                sites.Add(new[]{-ow/2,.015,-1.0,0.0});
                sites.Add(new[]{ow/2,.015,1.0,0.0});
            }
            else foreach(double x in centers)foreach(int s in sides)sites.Add(new[]{x,s*oh/2,0.0,(double)s});
            double activeZ=0;
            void Profile(double z,string name,Action draw){activeZ=z;Sketch(m,plane,z,name,draw);}
            // A reference plane can reverse either sketch axis. Map asymmetric
            // coupon rectangles through the actual model-to-sketch transform.
            void Box(double x1,double y1,double x2,double y2)
            {
                MathUtility math=(MathUtility)app.GetMathUtility();
                MathTransform tx=m.SketchManager.ActiveSketch.ModelToSketchTransform;
                var pts=new[]{new[]{x1,y1,activeZ},new[]{x2,y1,activeZ},new[]{x2,y2,activeZ},new[]{x1,y2,activeZ}};
                var p=new double[4][];
                for(int i=0;i<4;i++)p[i]=(double[])((MathPoint)((MathPoint)math.CreatePoint(pts[i])).MultiplyTransform(tx)).ArrayData;
                for(int i=0;i<4;i++)Line(m,p[i][0],p[i][1],p[(i+1)%4][0],p[(i+1)%4][1]);
            }
            void LatchBoxes(double y1,double y2,double halfWidth)
            {
                foreach(var site in sites)
                {
                    double u1=y1-oh/2,u2=y2-oh/2,nx=site[2],ny=site[3];
                    double x1=site[0]+nx*u1+ny*halfWidth,yA=site[1]+ny*u1-nx*halfWidth;
                    double x2=site[0]+nx*u2-ny*halfWidth,yB=site[1]+ny*u2+nx*halfWidth;
                    Box(Math.Min(x1,x2),Math.Min(yA,yB),Math.Max(x1,x2),Math.Max(yA,yB));
                }
            }
            bool OnLatchEdge(double[] a,double[] e,double radial)
            {
                foreach(var s in sites)
                {
                    double ra=(a[0]-s[0])*s[2]+(a[1]-s[1])*s[3],re=(e[0]-s[0])*s[2]+(e[1]-s[1])*s[3];
                    double ta=-(a[0]-s[0])*s[3]+(a[1]-s[1])*s[2],te=-(e[0]-s[0])*s[3]+(e[1]-s[1])*s[2];
                    if(Near(ra,radial)&&Near(re,radial)&&Near(ta+te,0)&&Near(Math.Abs(ta-te),beamW))return true;
                }
                return false;
            }
            void RoundAt(double width,double height,double radius,double x,double y)
            {
                MathUtility math=(MathUtility)app.GetMathUtility();
                double[] p=(double[])((MathPoint)((MathPoint)math.CreatePoint(new[]{x,y,activeZ})).MultiplyTransform(m.SketchManager.ActiveSketch.ModelToSketchTransform)).ArrayData;
                RoundRectShift(m,width,height,radius,p[0],p[1]);
            }
            if(!front)
            {
                Profile(0,"后框底板轮廓",()=>{if(sample)Box(-.012,oh/2-.008,.012,oh/2);else RoundRect(m,ow,oh,outerR);});
                features.Add(Extrude(m,b,"后背板_厚"+b*1000+"mm"));
                if(!sample)
                {
                    if(reinforced)
                    {
                        if(w<.24||h<.15)throw new ArgumentException("加强版通风槽布局需要机身至少240x150mm");
                        Profile(0,"背板圆角通风槽_50x8_R3",()=>{
                            foreach(double x in new[]{-.087,-.029,.029,.087})
                                for(int row=0;row<10;row++)
                                {double y=(row-4.5)*.012;if(!ports||!SlotNearIntake(x,y,intake))RoundAt(.050,.008,.003,x,y);}
                        });
                        features.Add(Cut(m,b+.001,true,true,"背板通风槽_保留4mm横筋和8mm纵筋"));
                        if(ports)
                        {
                            Profile(0,"背面左上进风窗_距左60上30的40mm风口外加5mm",()=>RoundAt(intake[2],intake[2],.003,intake[0],intake[1]));
                            features.Add(Cut(m,b+.001,true,true,"独立进风窗口_默认50x50mm"));
                        }
                    }
                    else
                    {
                        Profile(0,"背面散热开口",()=>RoundRect(m,w-2*overlap,h-2*overlap,.0008));
                        features.Add(Cut(m,b+.001,true,true,"背面大面积镂空"));
                    }
                }
                Profile(b,"四角护壁轮廓",()=>{
                    if(sample)Box(-.012,ih/2,.012,oh/2);
                    else {RoundRect(m,ow,oh,outerR);RoundRect(m,iw,ih,ir);}
                });
                features.Add(Extrude(m,rearTop-b,"护壁_至前后接缝"));
                if(!sample)
                {
                    Profile(b,"四边通风及接口避让",()=>{
                        Box(-ow/2+cornerL,ih/2-.005,ow/2-cornerL,oh/2+.001);
                        Box(-ow/2+cornerL,-oh/2-.001,ow/2-cornerL,-ih/2+.005);
                        Box(iw/2-.005,-oh/2+cornerL,ow/2+.001,oh/2-cornerL);
                        Box(-ow/2-.001,-oh/2+cornerL,-iw/2+.005,oh/2-cornerL);
                    });
                    features.Add(Cut(m,rearTop,true,true,"侧面开放_四角留"+cornerL*1000+"mm"));
                    if(ports)
                    {
                        Profile(b,"左右充电口上段50mm完整避让",()=>Box(-ow,upperClearY,ow,oh));
                        features.Add(Cut(m,rearTop,true,true,"移除上方两角立壁_不挡开机及充电"));
                        Profile(b,"移位卡扣的两侧支座",()=>{
                            Box(iw/2,.006,ow/2,.024);Box(-ow/2,.006,-iw/2,.024);
                        });
                        features.Add(Extrude(m,rearTop-b,"侧扣支座_中心距顶部66.5mm"));
                    }
                    if(gap>0)
                    {
                        Profile(b,"机身背部四点支撑",()=>{
                            foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1})
                            {double px=sx*(w/2-.011),py=sy*(h/2-.011);Box(px-.006,py-.006,px+.006,py+.006);}
                        });
                        features.Add(Extrude(m,gap,"四个支撑台_保留"+gap*1000+"mm背部间隙"));
                    }
                }
                Profile(toothBottom-.0003,"外侧锁扣容纳槽",()=>LatchBoxes(toothInner-.0004,oh/2+.001,beamW/2+.0004));
                features.Add(Cut(m,.0022,true,false,"卡槽_宽"+(beamW+.0008)*1000+"高2.2深0.9"));
                m.MaterialPropertyValues=new double[]{.18,.24,.30,.35,.75,.2,.2,0,0};
                return new[]{sample?.024:ow,sample?.008:oh,rearTop};
            }
            Profile(faceBottom,"前框及屏幕开口轮廓",()=>{
                if(sample)Box(-.012,oh/2-.005,.012,oh/2);
                else {RoundRect(m,ow,oh,outerR);RoundRect(m,w-.0028,h-.0028,.0008);}
            });
            features.Add(Extrude(m,frontT,"屏幕侧前框_厚"+frontT*1000+"mm"));
            if(ports&&!sample)
            {
                Profile(faceBottom,"正面上边左侧开机键缺口",()=>Box(-ow,h/2-.002,-w/2+.060,oh));
                features.Add(Cut(m,frontT+.001,true,true,"左上开机键60mm范围让位"));
            }
            Profile(faceBottom,"卡扣根部支座",()=>LatchBoxes(oh/2-.0008,beamOuter+.0006,beamW/2));
            features.Add(Extrude(m,frontT,"卡扣与前框连接支座"));
            Profile(toothBottom,"弹性悬臂轮廓",()=>LatchBoxes(beamInner,beamOuter,beamW/2));
            features.Add(Extrude(m,faceBottom-toothBottom+.0002,"悬臂_厚"+beamT*1000+"宽"+beamW*1000));
            // Root fillets lower the stress concentration where each beam joins the front frame.
            var rootEdges=new List<Edge>();
            foreach(Edge edge in (object[])Body(m).GetEdges())
            {
                Vertex va=edge.GetStartVertex() as Vertex,vb=edge.GetEndVertex() as Vertex;
                if(va==null||vb==null)continue;
                double[] a=(double[])va.GetPoint(),z=(double[])vb.GetPoint();
                if(Near(a[2],faceBottom)&&Near(z[2],faceBottom)
                    &&(OnLatchEdge(a,z,beamInner-oh/2)||OnLatchEdge(a,z,beamOuter-oh/2)))rootEdges.Add(edge);
            }
            if(rootEdges.Count!=sites.Count*2)throw new InvalidOperationException("卡扣根部选边数不符: "+rootEdges.Count);
            m.ClearSelection2(true);
            var filletData=m.FeatureManager.CreateDefinition((int)swFeatureNameID_e.swFmFillet) as SimpleFilletFeatureData2;
            if(filletData==null||!filletData.Initialize((int)swSimpleFilletType_e.swConstRadiusFillet))throw new InvalidOperationException("卡扣圆角初始化失败");
            filletData.DefaultRadius=rootR;filletData.PropagateToTangentFaces=false;
            filletData.ConicTypeForCrossSectionProfile=(int)swFeatureFilletProfileType_e.swFeatureFilletCircular;
            filletData.OverflowType=(int)swFilletOverFlowType_e.swFilletOverFlowType_Default;
            SelectData sd=((SelectionMgr)m.SelectionManager).CreateSelectData();sd.Mark=1;
            foreach(Edge e in rootEdges)if(!((Entity)e).Select4(true,sd))throw new InvalidOperationException("卡扣圆角边选择失败");
            Feature fillet=m.FeatureManager.CreateFeature(filletData) as Feature;
            Require(fillet,"卡扣根部圆角");fillet.Name="卡扣根部_R"+rootR*1000;features.Add(fillet);
            Profile(toothBottom,"向内锁钩轮廓",()=>LatchBoxes(toothInner,beamInner+.00005,beamW/2));
            features.Add(Extrude(m,.0016,"卡钩_有效咬合0.5mm"));
            m.ClearSelection2(true);int count=0;
            foreach(Edge edge in (object[])Body(m).GetEdges())
            {
                Vertex va=edge.GetStartVertex() as Vertex,vb=edge.GetEndVertex() as Vertex;
                if(va==null||vb==null)continue;
                double[] a=(double[])va.GetPoint(),z=(double[])vb.GetPoint();
                if(Near(a[2],toothBottom)&&Near(z[2],toothBottom)&&OnLatchEdge(a,z,toothInner-oh/2))
                {if(!((Entity)edge).Select4(true,null))throw new InvalidOperationException("导入边选择失败");count++;}
            }
            if(count!=sites.Count)throw new InvalidOperationException("卡扣导入边数不符: "+count);
            Feature lead=m.FeatureManager.InsertFeatureChamfer(0,(int)swChamferType_e.swChamferAngleDistance,.001,Math.PI/4,0,0,0,0);
            Require(lead,"卡扣导入斜面");lead.Name="卡钩导入斜面_1x45";features.Add(lead);
            Profile(toothBottom,"外露释放拨片",()=>LatchBoxes(beamOuter-.0001,beamOuter+.001,beamW/2));
            features.Add(Extrude(m,.0012,"向外拨开释放卡扣"));
            m.MaterialPropertyValues=new double[]{.93,.37,.12,.35,.75,.2,.2,0,0};
            return new[]{sample?.024:ports?ow+2*(.0015+beamT):ow,sample?.0065+beamT:ports?oh+.0015+beamT:oh+2*(.0015+beamT),faceTop-toothBottom};
        }
        static double[] IntakeLayout(JObject args,double w,double h)
        {
            double left=Mm(args,"intakeLeftMm",60),top=Mm(args,"intakeTopMm",30),size=Mm(args,"intakeSizeMm",40);
            double cx=w/2-left-size/2,cy=h/2-top-size/2,window=size+.010;
            if((args?["portLayoutV4"]?.Value<bool>()??false)&&(left<.005||top<.005||left+size+.005>w||top+size+.005>h))
                throw new ArgumentException("进风窗口含5mm边余量必须位于机身投影范围内");
            return new[]{cx,cy,window};
        }
        static bool SlotNearIntake(double x,double y,double[] intake)
        {double half=intake[2]/2+.002;return x+.025>intake[0]-half&&x-.025<intake[0]+half&&y+.004>intake[1]-half&&y-.004<intake[1]+half;}
        static void RoundRectShift(ModelDoc2 m,double w,double h,double r,double cx,double cy)
        {
            double x=w/2,y=h/2;
            Line(m,cx-x+r,cy-y,cx+x-r,cy-y);Arc(m,cx+x-r,cy-y+r,cx+x-r,cy-y,cx+x,cy-y+r);
            Line(m,cx+x,cy-y+r,cx+x,cy+y-r);Arc(m,cx+x-r,cy+y-r,cx+x,cy+y-r,cx+x-r,cy+y);
            Line(m,cx+x-r,cy+y,cx-x+r,cy+y);Arc(m,cx-x+r,cy+y-r,cx-x+r,cy+y,cx-x,cy+y-r);
            Line(m,cx-x,cy+y-r,cx-x,cy-y+r);Arc(m,cx-x+r,cy-y+r,cx-x,cy-y+r,cx-x+r,cy-y);
        }
    }
}
