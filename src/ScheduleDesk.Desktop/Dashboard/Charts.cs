using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScheduleDesk.Application;
namespace ScheduleDesk.Desktop.Dashboard;

public abstract class DashboardChartSurface : FrameworkElement {
    public static readonly DependencyProperty ModelProperty=DependencyProperty.Register(nameof(Model),typeof(DashboardViewModel),typeof(DashboardChartSurface),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender,ModelChanged));
    public DashboardViewModel? Model {get=>(DashboardViewModel?)GetValue(ModelProperty);set=>SetValue(ModelProperty,value);}
    protected abstract DashboardChartKind Kind {get;}
    protected DashboardChartSurface(){ClipToBounds=true;ToolTip="Mock · 移动鼠标查看演示数值";Loaded+=(_,_)=>Attach();Unloaded+=(_,_)=>Detach();}
    private DashboardViewModel? observed;
    private static void ModelChanged(DependencyObject d,DependencyPropertyChangedEventArgs e){var chart=(DashboardChartSurface)d;chart.Detach();chart.Attach();}
    private void Attach(){if(observed==Model)return;observed=Model;if(observed!=null)observed.PropertyChanged+=Changed;}
    private void Detach(){if(observed!=null)observed.PropertyChanged-=Changed;observed=null;}
    private void Changed(object? sender,PropertyChangedEventArgs e)=>InvalidateVisual();
    protected Brush Token(string key)=>(Brush)(TryFindResource(key)??Brushes.SlateGray);
    protected void Text(DrawingContext dc,string text,double x,double y,double size=10,Brush? color=null){
        var formatted=new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),size,color??Token("Muted"),VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted,new(x,y));
    }
    protected void Line(DrawingContext dc,Point a,Point b,string key="Line",double width=1)=>dc.DrawLine(new(Token(key),width),a,b);
    protected override void OnRender(DrawingContext dc) {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.White,null,new Rect(RenderSize));
        if(Model?.Data is not MockDashboardData data || ActualWidth<80 || ActualHeight<30){Text(dc,"无可用演示数据",4,4);return;}
        switch(Kind){case DashboardChartKind.Progress:DrawTrend(dc,data);break;case DashboardChartKind.Discipline:DrawDisciplines(dc,data);break;default:DrawRisk(dc,data);break;}
    }
    public double EffectivePlotHeight => Math.Max(1,ActualHeight-50);
    public double EffectiveRiskBarHeight => Math.Max(0,ActualHeight-64);
    private (double left,double top,double width,double height) Plot => (40,14,Math.Max(1,ActualWidth-56),EffectivePlotHeight);
    private IEnumerable<TrendPoint> Trend(MockDashboardData data)=>Model?.Filter=="数据日期之后"?data.Trend.Where(x=>x.Date>=data.DataDate):data.Trend;
    private void DrawTrend(DrawingContext dc,MockDashboardData data) {
        var p=Plot;var points=Trend(data).ToArray();if(points.Length<2)return;
        var first=points[0].Date.DayNumber;var range=Math.Max(1,points[^1].Date.DayNumber-first);
        Point Pos(TrendPoint t,double v)=>new(p.left+(t.Date.DayNumber-first)*p.width/range,p.top+(100-v)*p.height/100);
        for(int percent=0;percent<=100;percent+=25){double y=p.top+(100-percent)*p.height/100;Line(dc,new(p.left,y),new(p.left+p.width,y));Text(dc,percent+"%",0,y-7,10);}
        var indices=p.width<260?new[]{0,points.Length/2,points.Length-1}:new[]{0,points.Length/4,points.Length/2,points.Length*3/4,points.Length-1};
        foreach(var index in indices.Distinct()){var t=points[index];double x=Pos(t,0).X;Text(dc,t.Date.ToString("yy.MM"),Math.Clamp(x-15,0,ActualWidth-32),p.top+p.height+8,10);}
        Text(dc,"日期 / 年.月",Math.Max(40,ActualWidth-77),ActualHeight-13,9);
        if(data.DataDate.DayNumber>=first){
            double dateX=p.left+(data.DataDate.DayNumber-first)*p.width/range;
            var pen=new Pen(Token("RiskAttention"),1){DashStyle=DashStyles.Dash};dc.DrawLine(pen,new(dateX,p.top),new(dateX,p.top+p.height));
            Text(dc,"Data Date",Math.Clamp(dateX+3,p.left,ActualWidth-59),p.top+2,10,Token("RiskAttention"));
        }
        void Series(Func<TrendPoint,double?> read,string color,bool visible,bool dash) {
            if(!visible)return;
            var pen=new Pen(Token(color),3.2){DashStyle=dash?DashStyles.Dash:DashStyles.Solid};
            Point? prior=null;
            foreach(var t in points){var value=read(t);if(value is null){prior=null;continue;}var pos=Pos(t,value.Value);if(prior is Point previous)dc.DrawLine(pen,previous,pos);if(color=="Accent")dc.DrawEllipse(Token(color),null,pos,2.5,2.5);prior=pos;}
        }
        Series(t=>t.Plan,"ChartPlan",Model!.ShowPlan,false);Series(t=>t.Forecast,"Scenario",Model.ShowForecast,true);Series(t=>t.Actual,"Accent",Model.ShowActual,false);
        if(Model.ShowPlan && Model.ShowActual && points.Any(t=>t.Date==data.DataDate)) {
            var current=points.Single(t=>t.Date==data.DataDate);var actual=Pos(current,data.ActualPercent);var plan=Pos(current,data.PlannedPercent);
            dc.DrawLine(new Pen(Token("RiskHigh"),2),plan,actual);
            dc.DrawEllipse(Brushes.White,new Pen(Token("ChartPlan"),2),plan,4,4);dc.DrawEllipse(Token("Accent"),new Pen(Brushes.White,1),actual,4,4);
            double left=Math.Clamp(actual.X+10,p.left,Math.Max(p.left,ActualWidth-158));double top=Math.Clamp(actual.Y+15,p.top,Math.Max(p.top,p.top+p.height-40));
            dc.DrawRoundedRectangle(Token("Paper"),null,new(left,top,144,36),3,3);
            Text(dc,$"计划 {data.PlannedPercent:0.0}% / 实际 {data.ActualPercent:0.0}%",left+6,top+3,10,Token("Ink"));
            Text(dc,$"偏差 {data.Deviation:+0.0;-0.0;0.0} 个百分点 · Mock",left+6,top+19,10,Token("RiskHigh"));
        }
    }
    private IEnumerable<DisciplineProgress> Disciplines(MockDashboardData data)=>Model?.Filter is "土建工程" or "机电安装" or "工艺系统" or "装修工程"?data.Disciplines.Where(x=>x.Name==Model.Filter):data.Disciplines;
    private void DrawDisciplines(DrawingContext dc,MockDashboardData data) {
        var values=Disciplines(data).ToArray();double row=(ActualHeight-8)/Math.Max(1,values.Length);
        double left=Math.Min(84,ActualWidth*.32),width=Math.Max(1,ActualWidth-left-44);
        for(int i=0;i<values.Length;i++){
            var item=values[i];double barHeight=Math.Min(14,Math.Max(10,row*.30));double y=4+i*row+(row-barHeight)/2;
            Text(dc,item.Name,0,y,11);
            dc.DrawRectangle(Token("Paper"),null,new(left,y,width,barHeight));
            dc.DrawRectangle(Token(i==0?"ChartPlan":"Accent"),null,new(left,y,width*item.Actual/100,barHeight));
            Text(dc,item.Actual+"%",left+width+7,y-1,12,Token("Ink"));
        }
    }
    private void DrawRisk(DrawingContext dc,MockDashboardData data) {
        var levels=new[]{RiskLevel.High,RiskLevel.Medium,RiskLevel.Low}.Where(l=>Model?.Filter=="全部" || DashboardViewModel.LevelLabel(l)==Model?.Filter).ToArray();
        double col=ActualWidth/Math.Max(1,levels.Length),baseline=ActualHeight-24;
        int max=Math.Max(1,data.Risks.GroupBy(x=>x.Level).Select(g=>g.Count()).DefaultIfEmpty(0).Max());
        foreach(var (level,i) in levels.Select((l,i)=>(l,i))) {
            int count=data.Risks.Count(r=>r.Level==level);double height=EffectiveRiskBarHeight*count/max;
            double width=Math.Min(76,col*.56),x=col*i+(col-width)/2;
            string color=level==RiskLevel.High?"RiskHigh":level==RiskLevel.Medium?"RiskAttention":"Accent";
            if(level==RiskLevel.High && count>0)dc.DrawRoundedRectangle(Token("RiskHighSurface"),null,new(col*i+2,2,Math.Max(0,col-4),Math.Max(0,ActualHeight-3)),3,3);
            dc.DrawRectangle(Token("Paper"),null,new(x,baseline-EffectiveRiskBarHeight,width,EffectiveRiskBarHeight));
            dc.PushOpacity(level==RiskLevel.Low?.6:1);
            dc.DrawRectangle(Token(color),null,new(x,baseline-height,width,height));
            dc.Pop();
            Text(dc,count+" 项",x,Math.Max(3,baseline-height-23),12,Token(color));
            string label=DashboardViewModel.LevelLabel(level)+(level==RiskLevel.High && count>0?" · 优先":"");
            double labelWidth=level==RiskLevel.High?64:34;
            Text(dc,label,Math.Max(col*i,(col*i+(col-labelWidth)/2)),baseline+5,10,Token(color));
        }
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);if(Model?.Data is not MockDashboardData data)return;var pos=e.GetPosition(this);
        if(Kind==DashboardChartKind.Progress) {
            var values=Trend(data).ToArray();var p=Plot;double day=values[0].Date.DayNumber+Math.Clamp((pos.X-p.left)/p.width,0,1)*(values[^1].Date.DayNumber-values[0].Date.DayNumber);
            var nearest=values.MinBy(x=>Math.Abs(x.Date.DayNumber-day))!;
            ToolTip=$"Mock · {nearest.Date:yyyy-MM-dd}\n计划 {nearest.Plan:0.#}% / 实际 {(nearest.Actual.HasValue?nearest.Actual+"%":"无实绩")} / F1 {(nearest.Forecast.HasValue?nearest.Forecast+"%":"无情景值")}";
        } else if(Kind==DashboardChartKind.Discipline) {
            var rows=Disciplines(data).ToArray();int index=Math.Clamp((int)((pos.Y-4)/((ActualHeight-8)/Math.Max(1,rows.Length))),0,rows.Length-1);
            var d=rows[index];ToolTip=$"Mock · {d.Name}：完成 {d.Actual}% / 权重 {d.Weight:P0} / 总体贡献 {d.Weight*d.Actual:0.00} 个百分点";
        } else ToolTip="Mock · "+string.Join(" / ",data.Risks.Where(x=>Model.Filter=="全部" || DashboardViewModel.LevelLabel(x.Level)==Model.Filter).GroupBy(x=>x.Level).Select(g=>$"{DashboardViewModel.LevelLabel(g.Key)} {g.Count()}项"));
    }
}
public sealed class ProgressTrendChart:DashboardChartSurface {protected override DashboardChartKind Kind=>DashboardChartKind.Progress;}
public sealed class DisciplineProgressView:DashboardChartSurface {protected override DashboardChartKind Kind=>DashboardChartKind.Discipline;}
public sealed class RiskOverviewView:DashboardChartSurface {protected override DashboardChartKind Kind=>DashboardChartKind.Risk;}

/// <summary>Original native vector illustration: filled roof planes, repeated portal
/// frames, purlins, cross bracing, steel flange highlights and cast shadows.</summary>
public sealed class IndustrialStructure : FrameworkElement {
    protected override void OnRender(DrawingContext dc) {
        double w=ActualWidth,h=ActualHeight;if(w<=0 || h<=0)return;
        Point P(double x,double y)=>new(x*w,y*h);
        Brush B(string color)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Brush Gradient(string a,string b)=>new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a),(Color)ColorConverter.ConvertFromString(b),45);
        void Plane(Brush fill,params Point[] points) {
            var path=new StreamGeometry();using(var context=path.Open()){context.BeginFigure(points[0],true,true);context.PolyLineTo(points.Skip(1).ToArray(),true,false);}path.Freeze();
            dc.DrawGeometry(fill,new Pen(B("#507C90"),.7),path);
        }
        Point Shift(Point p,double dx,double dy)=>new(p.X+dx,p.Y+dy);
        void Beam(Point a,Point b,double weight=1) {
            double t=Math.Clamp(h*.026,2.5,5)*weight;
            dc.DrawLine(new Pen(B("#071724"),t+2),Shift(a,1.5,2),Shift(b,1.5,2));
            dc.DrawLine(new Pen(Gradient("#B8D4DD","#436A80"),t),a,b);
            dc.DrawLine(new Pen(B("#D8EDF0"),.8),Shift(a,-.5,-.7),Shift(b,-.5,-.7));
        }
        var ground=new RadialGradientBrush((Color)ColorConverter.ConvertFromString("#AA06121E"),Colors.Transparent);
        dc.DrawEllipse(ground,null,P(.53,.88),w*.49,h*.13);
        Plane(Gradient("#214054","#0A1C2C"),P(.08,.88),P(.68,.92),P(.90,.72),P(.30,.68));
        // Rear portal frames appear through the roof and open industrial frontage.
        for(int i=4;i>=0;i--) {
            double d=i/4d,dx=.22*d,dy=-.20*d;
            Beam(P(.08+dx,.88+dy),P(.08+dx,.55+dy),.65);
            Beam(P(.08+dx,.55+dy),P(.36+dx,.38+dy),.75);
            Beam(P(.36+dx,.38+dy),P(.68+dx,.59+dy),.75);
            Beam(P(.68+dx,.59+dy),P(.68+dx,.92+dy),.65);
        }
        Plane(Gradient("#58849A","#244A63"),P(.08,.55),P(.36,.38),P(.58,.18),P(.30,.35));
        Plane(Gradient("#386A83","#17384E"),P(.36,.38),P(.68,.59),P(.90,.39),P(.58,.18));
        Plane(Gradient("#31576D","#132C3F"),P(.68,.59),P(.90,.39),P(.90,.72),P(.68,.92));
        // Longitudinal roof purlins and facade bays establish depth and mass.
        for(int i=0;i<=7;i++) {
            double t=i/7d;
            double x=.08+.60*t;
            double y=t<=.4667?.55-.17*t/.4667:.38+.21*(t-.4667)/.5333;
            dc.DrawLine(new Pen(B("#83AAB9"),.9),P(x,y),P(x+.22,y-.20));
        }
        for(int i=0;i<=5;i++) {
            double d=i/5d;
            Beam(P(.68+.22*d,.92-.20*d),P(.68+.22*d,.59-.20*d),.65);
            if(i<5)Plane(Gradient("#80BAC8","#3A6C86"),
                P(.684+.22*d,.64-.20*d),P(.716+.22*d,.61-.20*d),
                P(.716+.22*d,.69-.20*d),P(.684+.22*d,.72-.20*d));
        }
        Beam(P(.08,.55),P(.36,.38),1.15);Beam(P(.36,.38),P(.68,.59),1.15);
        Beam(P(.36,.38),P(.58,.18),.9);Beam(P(.68,.59),P(.90,.39),.9);
        for(int i=0;i<=4;i++) {
            double t=i/4d,x=.08+.60*t;
            double roof=t<=.4667?.55-.17*t/.4667:.38+.21*(t-.4667)/.5333;
            double floor=.88+.04*t;
            Beam(P(x,floor),P(x,roof),1.1);
            dc.DrawEllipse(B("#D5E8EB"),null,P(x,roof+.025),1.3,1.3);
        }
        Beam(P(.08,.67),P(.68,.71),.65);
        // Bracing and open loading bays create a construction rather than a logo.
        dc.DrawLine(new Pen(B("#7EA7B8"),1.1),P(.08,.88),P(.23,.47));
        dc.DrawLine(new Pen(B("#7EA7B8"),1.1),P(.23,.89),P(.08,.55));
        dc.DrawLine(new Pen(B("#61CFCC"),1.6),P(.08,.88),P(.68,.92));
    }
}

