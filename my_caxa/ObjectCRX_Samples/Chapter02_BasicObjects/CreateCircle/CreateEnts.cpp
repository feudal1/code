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

//圆心点 半径创建圆
CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter, double radius)
{
	CRxGeVector3d vec(0, 0, 1);
	return CCreateEnts::CreateCircle(ptCenter, vec, radius);
}

CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter,CRxGeVector3d vec, double radius)
{
	CRxDbCircle *pCircle = new CRxDbCircle(ptCenter, vec, radius);
	// 将实体添加到图形数据库
	CRxDbObjectId circleId;
	circleId = CCreateEnts::AddToModelSpace(pCircle);
	return circleId;
}

CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint2d pt1, CRxGePoint2d pt2)
{
	// 计算圆心和半径
	CRxGePoint2d pt = CCalculation::MiddlePoint(pt1, pt2);
	CRxGePoint3d ptCenter(pt[X], pt[Y], 0); // 圆心
	double radius = pt1.distanceTo(pt2) / 2;
	// 创建圆
	return CCreateEnts::CreateCircle(ptCenter, radius);
}

CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint2d pt1, CRxGePoint2d pt2,CRxGePoint2d pt3)
{
	// 使用几何类
	CRxGeCircArc2d geArc(pt1, pt2, pt3);
	CRxGePoint3d ptCenter(geArc.center().x, geArc.center().y, 0);
	return CCreateEnts::CreateCircle(ptCenter, geArc.radius());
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