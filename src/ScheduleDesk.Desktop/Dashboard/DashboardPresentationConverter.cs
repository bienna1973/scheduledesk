using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using ScheduleDesk.Application;

namespace ScheduleDesk.Desktop.Dashboard;

/// <summary>Presentation-only summaries of the unchanged Mock read model.</summary>
public sealed class DashboardPresentationConverter : IValueConverter {
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture) {
        if(value is not MockDashboardData data)return "无演示数据";
        var final=data.Milestones.FirstOrDefault(x=>x.Planned==data.ContractDate)??data.Milestones.LastOrDefault();
        return (string)parameter switch {
            "ForecastDate" => final is null?"情景日期待确认":$"F1 情景 {final.Forecast:yyyy.MM.dd}",
            "ForecastSummary" => final is null?"情景待确认":$"F1 {final.Forecast:yyyy.MM.dd} · {final.DeviationDays:+0;-0;0}天（Mock）",
            "ForecastDelta" => final is null?"偏差待确认":$"较合同 {final.DeviationDays:+0;-0;0} 天 · 仅模拟",
            "ProgressGap" => $"计划 {data.PlannedPercent:0.0}%   /   实际 {data.ActualPercent:0.0}%   /   偏差 {data.Deviation:+0.0;-0.0;0.0} 个百分点",
            "PriorityRisk" => data.Risks.FirstOrDefault(x=>x.Level==RiskLevel.High)?.Title??"暂无高风险",
            _ => data.Source
        };
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}

