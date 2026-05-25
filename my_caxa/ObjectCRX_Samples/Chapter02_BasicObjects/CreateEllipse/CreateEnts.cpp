#include "StdAfx.h"
#include "CreateEnts.h"
#include "Calculation.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "dbents.h"
#include "gearc2d.h"
#include "dbelipse.h"
#include "dbspline.h"

CreateEnts::CreateEnts(void)
{
}


CreateEnts::~CreateEnts(void)
{
}

CRxDbObjectId CreateEnts::CreateSpline(const CRxGePoint3dArray& points,const CRxGeVector3d& startTangent, const CRxGeVector3d& endTangent,int order, double fitTolerance)
{
	assert(order >= 2 && order <= 26);
	CRxDbSpline *pSpline = new CRxDbSpline(points, startTangent,
		endTangent,
		order, fitTolerance);
	return CreateEnts::AddToModelSpace(pSpline);
}

//添加创建样条曲线的函数，输入参数包括样条曲线的拟合点、拟合曲线的阶数和允许的拟合误差
// 实现部分
CRxDbObjectId CreateEnts::CreateSpline(const CRxGePoint3dArray& points,int order, double fitTolerance)
{
	assert (order >= 2 && order <= 26);
	CRxDbSpline *pSpline = new CRxDbSpline(points,order, fitTolerance);
	CRxDbObjectId splineId;
	splineId = CreateEnts::AddToModelSpace(pSpline);
	return splineId;
}

//添加根据外接矩形创建椭圆的函数，输入参数为外接矩形的两个角点
CRxDbObjectId CreateEnts::CreateEllipse(CRxGePoint2d pt1, CRxGePoint2d pt2)
{
	// 计算椭圆的中心点
	CRxGePoint3d ptCenter;
	ptCenter = CCalculation::MiddlePoint(CCalculation::Pt2dTo3d(pt1),
		CCalculation::Pt2dTo3d(pt2));
	CRxGeVector3d vecNormal(0, 0, 1);
	CRxGeVector3d majorAxis(fabs(pt1.x - pt2.x) / 2, 0, 0);
	double ratio = fabs((pt1.y - pt2.y) / (pt1.x - pt2.x));
	return CreateEnts::CreateEllipse(ptCenter, vecNormal, majorAxis,
		ratio);
}

//创建椭圆
CRxDbObjectId CreateEnts::CreateEllipse(CRxGePoint3d ptCenter,CRxGeVector3d vecNormal, CRxGeVector3d majorAxis, double ratio)
{
	CRxDbEllipse *pEllipse = new CRxDbEllipse(ptCenter, vecNormal,majorAxis, ratio);
	return CreateEnts::AddToModelSpace(pEllipse);
}

CRxDbObjectId CreateEnts::AddToModelSpace(CRxDbEntity *pEnt)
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
