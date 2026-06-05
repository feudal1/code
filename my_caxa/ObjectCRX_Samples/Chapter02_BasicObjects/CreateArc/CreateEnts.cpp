#include "StdAfx.h"
#include "CreateEnts.h"
#include "Calculation.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "dbents.h"
#include "gearc2d.h"


CCreateEnts::CCreateEnts(void)
{
}


CCreateEnts::~CCreateEnts(void)
{
}


//创建圆弧
CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint3d ptCenter, CRxGeVector3d vec,double radius, double startAngle, double endAngle)
{
	CRxDbArc *pArc = new CRxDbArc(ptCenter, vec, radius, startAngle,
		endAngle);
	CRxDbObjectId arcId;
	arcId = CCreateEnts::AddToModelSpace(pArc);
	return arcId;
}

//XOY 平面创建圆弧
CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptCenter, double radius, double startAngle, double endAngle)
{
	CRxGeVector3d vec(0, 0, 1);
	return CCreateEnts::CreateArc(CCalculation::Pt2dTo3d(ptCenter),
		vec, radius, startAngle, endAngle);
}

//三点法创建圆弧
CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptStart, CRxGePoint2d ptOnArc,CRxGePoint2d ptEnd)
{
	// 使用几何类获得圆心、半径
	CRxGeCircArc2d geArc(ptStart,ptOnArc,ptEnd);
	CRxGePoint2d ptCenter = geArc.center();
	double radius = geArc.radius();
	// 计算起始和终止角度
	CRxGeVector2d vecStart(ptStart.x - ptCenter.x, ptStart.y - ptCenter.y);
	CRxGeVector2d vecEnd(ptEnd.x - ptCenter.x, ptEnd.y - ptCenter.y);
	double startAngle = vecStart.angle();
	double endAngle = vecEnd.angle();
	return CCreateEnts::CreateArc(ptCenter, radius, startAngle, endAngle);
}

//起点 圆心 终点 创建圆弧
CRxDbObjectId CCreateEnts::CreateArcSCE(CRxGePoint2d ptStart, CRxGePoint2d ptCenter,CRxGePoint2d ptEnd)
{
	// 计算半径
	double radius = ptCenter.distanceTo(ptStart);
	// 计算起、终点角度
	CRxGeVector2d vecStart(ptStart.x - ptCenter.x, ptStart.y - ptCenter.y);
	CRxGeVector2d vecEnd(ptEnd.x - ptCenter.x, ptEnd.y - ptCenter.y);
	double startAngle = vecStart.angle();
	double endAngle = vecEnd.angle();
	// 创建圆弧
	return CCreateEnts::CreateArc(ptCenter, radius, startAngle, endAngle);
}

//起点 圆心 圆弧角度 创建圆弧
CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptStart, CRxGePoint2d ptCenter,double angle)
{
	// 计算半径
	double radius = ptCenter.distanceTo(ptStart);
	// 计算起、终点角度
	CRxGeVector2d vecStart(ptStart.x - ptCenter.x, ptStart.y - ptCenter.y);
	double startAngle = vecStart.angle();
	double endAngle = startAngle + angle;
	// 创建圆弧
	return CCreateEnts::CreateArc(ptCenter, radius, startAngle, endAngle);
}

CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt)
{
	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将AcDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pEnt);


	// 关闭图形数据库的各种对象
	pBlockTable->close();
	pBlockTableRecord->close();
	pEnt->close();

	return lineId;
}