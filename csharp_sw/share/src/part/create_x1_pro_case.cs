using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>Native SW sketches/features. No imported STEP or mesh geometry.</summary>
    public static partial class CreateX1ProCase
    {
        public static JObject Create(SldWorks app, string path, JObject args)
        {
            path = Path.GetFullPath(path);
            if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("需要 SLDPRT 路径");
            foreach (string ext in new[] { ".sldprt", ".step", ".stl" })
                if (File.Exists(Path.ChangeExtension(path, ext))) throw new IOException("目标文件已存在，不覆盖: " + path);
            string kind = args?["kind"]?.ToString() ?? "case";
            bool snap=kind=="snap_front"||kind=="snap_rear"||kind=="snap_sample_front"||kind=="snap_sample_rear";
            if (!snap && kind != "case" && kind != "device" && kind != "coupon") throw new ArgumentException("未知 kind");
            double w = Mm(args,"widthMm",252), h = Mm(args,"heightMm",163), d = Mm(args,"thicknessMm",13);
            double r = Mm(args,"cornerRadiusMm",1.5), c = Mm(args,"clearanceMm",.4), t = Mm(args,"wallMm",2.4);
            double b = Mm(args,"backMm",1.8), overlap = Mm(args,"backOverlapMm",3), length = Mm(args,"cornerLengthMm",18);
            double standOff=(args?["standOffMm"]?.Value<double>()??0)/1000;
            if(double.IsNaN(standOff)||double.IsInfinity(standOff)||standOff<0||standOff>.01)throw new ArgumentException("standOffMm 范围0到10");
            double iw=w+2*c, ih=h+2*c, ir=r+c, ow=iw+2*t, oh=ih+2*t, or=ir+t;
            double lip=.001, zl=b+d+.0005, zt=zl+.0016;
            if (w<.08 || h<.06 || d<.005 || r>=Math.Min(w,h)/4 || overlap>=Math.Min(w,h)/4 || length<or+2*t || 2*length>=Math.Min(ow,oh) || ir<=lip)
                throw new ArgumentException("保护套参数组合不合法");
            string template=args?["templatePath"]?.ToString();
            if (!File.Exists(template)) template=app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            if (!File.Exists(template)) template=Path.Combine(Path.GetDirectoryName(typeof(CreateX1ProCase).Assembly.Location),"gb_part.prtdot");
            if (!File.Exists(template)) template=app.GetDocumentTemplate((int)swDocumentTypes_e.swDocPART,"",0,0,0);
            if (!File.Exists(template)) throw new IOException("没有可用的零件模板");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            ModelDoc2 m=app.NewDocument(Path.GetFullPath(template),0,0,0) as ModelDoc2;
            if(m==null) throw new InvalidOperationException("新建零件失败");
            var features=new List<Feature>();
            Feature plane=m.FirstFeature() as Feature;
            while(plane!=null && plane.GetTypeName2()!="RefPlane") plane=plane.GetNextFeature() as Feature;
            if(plane==null) throw new InvalidOperationException("没有前基准面");
            m.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swUnitSystem,0,(int)swUnitSystem_e.swUnitSystem_MMGS);
            double[] snapSize=null;
            if(snap)
                snapSize=BuildSnap(app,m,plane,features,kind,w,h,d,r,c,t,b,overlap,args);
            else if(kind=="device")
            {
                Sketch(m,plane,b+standOff,"机身轮廓_252x163_R为假设",()=>RoundRect(m,w,h,r));
                features.Add(Extrude(m,d,"机身厚度_13mm"));
                Sketch(m,plane,b+standOff+d,"屏幕区域_仅外观参考",()=>Rect(m,-.1179,-.0737,.1179,.0737));
                features.Add(Cut(m,.00005,false,false,"屏幕参考浅槽_0.05mm"));
                m.MaterialPropertyValues=new double[]{.16,.20,.25,.35,.75,.2,.2,0,0};
                foreach(Face2 f in (object[])Body(m).GetFaces())
                {
                    double[] bounds=(double[])f.GetBox();
                    if(Near(bounds[2],b+standOff+d-.00005) && Near(bounds[5],b+standOff+d-.00005))
                        f.MaterialPropertyValues=new double[]{.08,.26,.38,.4,.8,.25,.3,0,0};
                }
            }
            else
            {
                Sketch(m,plane,0,"保护套外轮廓",()=>RoundRect(m,ow,oh,or));
                features.Add(Extrude(m,zt,"外壳毛坯_总高16.9"));
                Sketch(m,plane,0,"背面大开口_246x157",()=>RoundRect(m,w-2*overlap,h-2*overlap,.0008));
                features.Add(Cut(m,zt+.01,true,true,"背面通风大开口"));
                Sketch(m,plane,b,"机身容纳轮廓_每边间隙0.4",()=>RoundRect(m,iw,ih,ir));
                features.Add(Cut(m,zl-b,true,false,"容纳腔_保留前沿"));
                Sketch(m,plane,zl,"正面扣边开口",()=>RoundRect(m,iw-2*lip,ih-2*lip,ir-lip));
                features.Add(Cut(m,zt,true,true,"正面开口_保留1mm扣边"));
                m.ClearSelection2(true);
                int selected=0;
                foreach(Edge edge in (object[])Body(m).GetEdges())
                {
                    Vertex v1=edge.GetStartVertex() as Vertex, v2=edge.GetEndVertex() as Vertex;
                    if(v1==null || v2==null) continue;
                    double[] a=(double[])v1.GetPoint(), e=(double[])v2.GetPoint();
                    if(Near(a[2],zl) && Near(e[2],zl) && Math.Abs(a[0])<=iw/2-lip+1e-7 && Math.Abs(e[0])<=iw/2-lip+1e-7
                        && Math.Abs(a[1])<=ih/2-lip+1e-7 && Math.Abs(e[1])<=ih/2-lip+1e-7)
                    { if(!((Entity)edge).Select4(true,null)) throw new InvalidOperationException("扣边倒角选边失败"); selected++; }
                }
                if(selected!=8) throw new InvalidOperationException("扣边倒角需要8条边，实际="+selected);
                Feature chamfer=m.FeatureManager.InsertFeatureChamfer(0,(int)swChamferType_e.swChamferAngleDistance,lip,Math.PI/4,0,0,0,0);
                Require(chamfer,"扣边45度导入斜面"); chamfer.Name="扣边导入斜面_1x45"; features.Add(chamfer);
                Sketch(m,plane,b,"四边中部开放轮廓",()=>{
                    Rect(m,-ow/2+length,ih/2-.005,ow/2-length,oh/2+.001);
                    Rect(m,-ow/2+length,-oh/2-.001,ow/2-length,-ih/2+.005);
                    Rect(m,iw/2-.005,-oh/2+length,ow/2+.001,oh/2-length);
                    Rect(m,-ow/2-.001,-oh/2+length,-iw/2+.005,oh/2-length);
                });
                features.Add(Cut(m,zt,true,true,"四边开放_保留四角及背框"));
                if(kind=="coupon")
                {
                    Sketch(m,plane,0,"角部试装截取_32x32",()=>{
                    Polygon(m,new[]{new[]{-ow,-oh},new[]{ow/2-.032,-oh},new[]{ow/2-.032,oh/2-.032},new[]{ow,oh/2-.032},new[]{ow,oh},new[]{-ow,oh}});
                    });
                    features.Add(Cut(m,zt+.01,true,true,"截取右上角试装块"));
                }
                m.MaterialPropertyValues=new double[]{.95,.39,.13,.35,.75,.15,.15,0,0};
            }
            m.ClearSelection2(true);m.ForceRebuild3(false);
            var checks=new JArray();
            foreach(var f in features){bool warn;int code=f.GetErrorCode2(out warn);checks.Add(new JObject{["name"]=f.Name,["type"]=f.GetTypeName2(),["error"]=code,["warning"]=warn});if(code!=0)throw new InvalidOperationException(f.Name+" 重建错误="+code);}
            Body2 solid=Body(m);double[] extents=Extents(solid);
            if(kind=="snap_rear"&&(args?["reinforced"]?.Value<bool>()??false))
            {
                double area=0;foreach(Face2 f in (object[])solid.GetFaces())
                {double[] fb=(double[])f.GetBox();if(Near(fb[2],0)&&Near(fb[5],0))area+=f.GetArea();}
                int slotCount=40;double intakeArea=0;
                if(args?["portLayoutV4"]?.Value<bool>()??false)
                {
                    double[] intake=IntakeLayout(args,w,h);slotCount=0;
                    foreach(double x in new[]{-.087,-.029,.029,.087})for(int row=0;row<10;row++)
                        if(!SlotNearIntake(x,(row-4.5)*.012,intake))slotCount++;
                    intakeArea=intake[2]*intake[2]-(4-Math.PI)*.003*.003;
                }
                double expected=ow*oh-(4-Math.PI)*or*or-slotCount*(.050*.008-(4-Math.PI)*.003*.003)-intakeArea;
                if(Math.Abs(area-expected)>1e-8)throw new InvalidOperationException("背板通风槽面积检查未通过");
            }
            double ew=kind=="device"?w:kind=="coupon"?.032:ow, eh=kind=="device"?h:kind=="coupon"?.032:oh, ed=kind=="device"?d:zt;
            if(snap){ew=snapSize[0];eh=snapSize[1];ed=snapSize[2];}
            if(!Near(extents[3]-extents[0],ew)||!Near(extents[4]-extents[1],eh)||!Near(extents[5]-extents[2],ed))
                throw new InvalidOperationException("实测外形不符: "+string.Join(",",extents.Select(x=>x*1000)));
            var props=m.Extension.CustomPropertyManager[""];
            Prop(props,"名称",kind=="device"?"游侠X1Pro机身外形参考":kind=="coupon"?"保护套角部试装块":"游侠X1Pro镂空保护套");
            Prop(props,"材料",kind=="device"?"外形参考模型":"TPU 95A（打印建议）");
            if(snap){Prop(props,"名称",kind.Contains("front")?"X1Pro前框_可释放卡扣":"X1Pro后框_卡槽");Prop(props,"材料","PETG 打印样件；卡扣需先试印验证");Prop(props,"连接方式","前后两片；四个外露可拨开卡扣；无螺丝；卡扣干涉量0.5mm，卡槽轴向余量0.3mm");}
            Prop(props,"制造状态","待实物试装；不是已验证成品");
            Prop(props,"建模方式","SolidWorks原生草图、拉伸、切除；非STEP导入。草图几何按输入坐标固定；深度为原生特征尺寸。");
            Prop(props,"尺寸依据","机身公开尺寸252x163x13mm；R1.5为假设；侧面曲面、接口位置、实际贴合及散热未验证。");
            Prop(props,"生成参数",(args??new JObject()).ToString(Newtonsoft.Json.Formatting.None));
            m.ShowNamedView2("*Isometric",(int)swStandardViews_e.swIsometricView);m.ViewZoomtofit2();m.GraphicsRedraw2();
            Save(m,path);Save(m,Path.ChangeExtension(path,".step"));
            int units=app.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swExportStlUnits);
            bool info=app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLShowInfoOnSave);
            bool binary=app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLBinaryFormat);
            bool preview=app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLPreview);
            bool coords=app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLDontTranslateToPositive);
            bool exportStl=args?["exportStl"]?.Value<bool>()??true;
            try{
                app.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swExportStlUnits,(int)swLengthUnit_e.swMM);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLShowInfoOnSave,false);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLBinaryFormat,true);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLPreview,false);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLDontTranslateToPositive,true);
                if(exportStl)Save(m,Path.ChangeExtension(path,".stl"));
            }finally{
                app.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swExportStlUnits,units);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLShowInfoOnSave,info);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLBinaryFormat,binary);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLPreview,preview);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLDontTranslateToPositive,coords);
            }
            return new JObject{["documentPath"]=path,["stepPath"]=Path.ChangeExtension(path,".step"),["stlPath"]=exportStl?Path.ChangeExtension(path,".stl"):null,
                ["kind"]=kind,["solidBodies"]=1,["dimensionsMm"]=new JArray((extents[3]-extents[0])*1000,(extents[4]-extents[1])*1000,(extents[5]-extents[2])*1000),
                ["features"]=checks,["nativeFeatures"]=true,["physicalFitVerified"]=false};
        }
        static double Mm(JObject a,string k,double v){double n=a?[k]?.Value<double>()??v;if(double.IsNaN(n)||double.IsInfinity(n)||n<=0)throw new ArgumentException(k);return n/1000;}
        static bool Near(double a,double b)=>Math.Abs(a-b)<1e-7;
        static void Require(Feature f,string n){if(f==null)throw new InvalidOperationException(n+"失败");}
        static void Prop(CustomPropertyManager p,string n,string v)=>p.Add3(n,(int)swCustomInfoType_e.swCustomInfoText,v,(int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
        static void Sketch(ModelDoc2 m,Feature plane,double offset,string name,Action draw)
        {
            m.ClearSelection2(true);plane.Select2(false,0);
            if(offset>0){var rp=m.FeatureManager.InsertRefPlane(8,offset,0,0,0,0) as RefPlane;if(rp==null)throw new InvalidOperationException("偏置基准面失败");m.ClearSelection2(true);((Feature)rp).Select2(false,0);}
            m.SketchManager.InsertSketch(true);
            Sketch s=m.SketchManager.ActiveSketch;
            if(s==null)throw new InvalidOperationException("进入草图失败");
            m.SketchManager.AddToDB=true;
            try{draw();}finally{m.SketchManager.AddToDB=false;}
            m.ClearSelection2(true);m.SketchManager.InsertSketch(true);
            Feature sf=(Feature)s;sf.Name=name;sf.Select2(false,0);
        }
        static void Line(ModelDoc2 m,double x1,double y1,double x2,double y2){var s=m.SketchManager.CreateLine(x1,y1,0,x2,y2,0);Fix(m,s);}
        static void Arc(ModelDoc2 m,double x,double y,double x1,double y1,double x2,double y2){var s=m.SketchManager.CreateArc(x,y,0,x1,y1,0,x2,y2,0,1);Fix(m,s);}
        static void Fix(ModelDoc2 m,SketchSegment s){if(s==null)throw new InvalidOperationException("草图几何失败");s.Select4(false,null);m.SketchAddConstraints("sgFIXED");}
        static void Rect(ModelDoc2 m,double x1,double y1,double x2,double y2){Line(m,x1,y1,x2,y1);Line(m,x2,y1,x2,y2);Line(m,x2,y2,x1,y2);Line(m,x1,y2,x1,y1);}
        static void Polygon(ModelDoc2 m,double[][] p){for(int i=0;i<p.Length;i++){var a=p[i];var b=p[(i+1)%p.Length];Line(m,a[0],a[1],b[0],b[1]);}}
        static void RoundRect(ModelDoc2 m,double w,double h,double r)
        {double x=w/2,y=h/2;Line(m,-x+r,-y,x-r,-y);Arc(m,x-r,-y+r,x-r,-y,x,-y+r);Line(m,x,-y+r,x,y-r);Arc(m,x-r,y-r,x,y-r,x-r,y);Line(m,x-r,y,-x+r,y);Arc(m,-x+r,y-r,-x+r,y,-x,y-r);Line(m,-x,y-r,-x,-y+r);Arc(m,-x+r,-y+r,-x,-y+r,-x+r,-y);}
        static Feature Extrude(ModelDoc2 m,double d,string n){var f=m.FeatureManager.FeatureExtrusion2(true,false,false,0,0,d,.001,false,false,false,false,0,0,false,false,false,false,true,true,true,0,0,false);Require(f,n);f.Name=n;return f;}
        static Feature Cut(ModelDoc2 m,double d,bool forward,bool through,string n){var f=m.FeatureManager.FeatureCut4(true,false,forward,through?1:0,0,d,.001,false,false,false,false,0,0,false,false,false,false,false,true,true,false,false,false,0,0,false,true);Require(f,n);f.Name=n;return f;}
        static Body2 Body(ModelDoc2 m){var b=((PartDoc)m).GetBodies2((int)swBodyType_e.swSolidBody,false) as object[];if(b==null||b.Length!=1)throw new InvalidOperationException("需要单一实体，实际="+(b?.Length??0));return (Body2)b[0];}
        static double[] Extents(Body2 b){double x,y,z;var a=new double[6];b.GetExtremePoint(-1,0,0,out x,out y,out z);a[0]=x;b.GetExtremePoint(0,-1,0,out x,out y,out z);a[1]=y;b.GetExtremePoint(0,0,-1,out x,out y,out z);a[2]=z;b.GetExtremePoint(1,0,0,out x,out y,out z);a[3]=x;b.GetExtremePoint(0,1,0,out x,out y,out z);a[4]=y;b.GetExtremePoint(0,0,1,out x,out y,out z);a[5]=z;return a;}
        static void Save(ModelDoc2 m,string p){int e=0,w=0;if(!m.Extension.SaveAs(p,0,(int)swSaveAsOptions_e.swSaveAsOptions_Silent,null,ref e,ref w)||e!=0||!File.Exists(p))throw new IOException("保存失败: "+p+" code="+e);}
    }
}
