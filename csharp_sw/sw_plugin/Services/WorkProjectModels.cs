using System;
using System.Collections.Generic;
using System.Xml.Serialization;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// work_projects.xml 根节点，与前端 <c>serializeWorkProjectsXml</c> / XmlSerializer 字段对齐。
    /// </summary>
    [XmlRoot("WorkProjectStore")]
    public sealed class WorkProjectStore
    {
        public WorkProjectStore()
        {
            Projects = new List<WorkProjectItem>();
        }

        public List<WorkProjectItem>? Projects { get; set; }
    }

    /// <summary>
    /// 单个流程项目行，与 TypeScript <c>WorkProjectItem</c> 及任务窗格历史格式一致。
    /// </summary>
    public sealed class WorkProjectItem
    {
        public string ProjectName { get; set; } = "";

        public bool ProjectCompleted { get; set; }

        public string ProjectAssemblyPath { get; set; } = "";

        /// <summary>历史字段，与 <c>ProjectAssemblyPath</c> 同义写入。</summary>
        public string FolderPath { get; set; } = "";

        public string RollerDrawing { get; set; } = "";
        public DateTime RollerDrawingUpdatedAt { get; set; }
        public string RollerFollowUp { get; set; } = "";

        public string PipeDrawing { get; set; } = "";
        public DateTime PipeDrawingUpdatedAt { get; set; }
        public string PipeFollowUp { get; set; } = "";

        public string SheetMetalDrawing { get; set; } = "";
        public DateTime SheetMetalDrawingUpdatedAt { get; set; }
        public string SheetMetalFollowUp { get; set; } = "";

        public string MachiningDrawing { get; set; } = "";
        public DateTime MachiningDrawingUpdatedAt { get; set; }
        public string MachiningFollowUp { get; set; } = "";

        public string PurchasedProcurement { get; set; } = "";
        public DateTime PurchasedProcurementUpdatedAt { get; set; }
        public string PurchasedFollowUp { get; set; } = "";

        public string BearingProcurement { get; set; } = "";
        public DateTime BearingProcurementUpdatedAt { get; set; }
        public string BearingFollowUp { get; set; } = "";

        public string TimingBeltProcurement { get; set; } = "";
        public DateTime TimingBeltProcurementUpdatedAt { get; set; }
        public string TimingBeltFollowUp { get; set; } = "";

        public string CylinderSelection { get; set; } = "";
        public DateTime CylinderSelectionUpdatedAt { get; set; }
        public string CylinderSelectionFollowUp { get; set; } = "";

        public string CountersinkMarkingDrawing { get; set; } = "";
        public DateTime CountersinkMarkingDrawingUpdatedAt { get; set; }
        public string CountersinkMarkingFollowUp { get; set; } = "";
    }
}
