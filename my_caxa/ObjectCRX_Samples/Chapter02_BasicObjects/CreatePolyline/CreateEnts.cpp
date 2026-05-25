#include "StdAfx.h"
#include "CreateEnts.h"
#include "CModifyEnt.h"
#include "Calculation.h"

#include "dbapserv.h"
#include "dbsymtb.h"
#include "dbents.h"
#include "gearc2d.h"
#include "dbpl.h"


CCreateEnts::CCreateEnts(void)
{
}


CCreateEnts::~CCreateEnts(void)
{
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

//创建多段线
CRxDbObjectId CCreateEnts::CreatePolyline (CRxGePoint2dArray points,double width)
{
	int numVertices = points.length();
	CRxDbPolyline *pPoly = new CRxDbPolyline();
	for(int i = 0; i < numVertices; i++)
	{
		pPoly->addVertexAt(i, points.at(i), 0, width,width);
	}
	CRxDbObjectId polyId;
	polyId = CCreateEnts::AddToModelSpace(pPoly);
	return polyId;
}

//创建一条包含 一条直线的多段线
CRxDbObjectId CCreateEnts::CreatePolyline(CRxGePoint2d ptStart,CRxGePoint2d ptEnd, double width)
{
	CRxGePoint2dArray points;
	points.append(ptStart);
	points.append(ptEnd);
	return CCreateEnts::CreatePolyline(points, width);
}


CRxDbObjectId CCreateEnts::CreatePolygon(CRxGePoint2d ptCenter, int number,double radius, double rotation, double width)
{
	CRxGePoint2dArray points;
	double angle = 2 * CCalculation::PI() / (double)number;
	for (int i = 0; i < number; i++)
	{
		CRxGePoint2d pt;
		pt.x = ptCenter.x + radius * cos(i * angle);
		pt.y = ptCenter.y + radius * sin(i * angle);
		points.append(pt);
	}
	CRxDbObjectId polyId = CCreateEnts::CreatePolyline(points, width);
	// 将其闭合
	CRxDbEntity *pEnt;
	acdbOpenAcDbEntity(pEnt, polyId, CRxDb::kForWrite);
	CRxDbPolyline *pPoly = CRxDbPolyline::cast(pEnt);
	if (pPoly != NULL)
	{
		//多段线闭合 失败？
		pPoly->setClosed(CAXA::kTrue);
	}
	pEnt->close();
	CCModifyEnt::Rotate(polyId, ptCenter, rotation);
	return polyId;
}

//创建矩形
CRxDbObjectId CCreateEnts::CreateRectangle(CRxGePoint2d pt1, CRxGePoint2d pt2,double width)
{
	// 提取两个角点的坐标值
	double x1 = pt1.x, x2 = pt2.x;
	double y1 = pt1.y, y2 = pt2.y;
	// 计算矩形的角点
	CRxGePoint2d ptLeftBottom(CCalculation::Min(x1, x2),
		CCalculation::Min(y1, y2));
	CRxGePoint2d ptRightBottom(CCalculation::Max(x1, x2),
		CCalculation::Min(y1, y2));
	CRxGePoint2d ptRightTop(CCalculation::Max(x1, x2),
		CCalculation::Max(y1, y2));
	CRxGePoint2d ptLeftTop(CCalculation::Min(x1, x2),
		CCalculation::Max(y1, y2));
	// 创建对应的多段线
	CRxDbPolyline *pPoly = new CRxDbPolyline();
	pPoly->addVertexAt(0, ptLeftBottom, 0, width, width);
	pPoly->addVertexAt(1, ptRightBottom, 0, width, width);
	pPoly->addVertexAt(2, ptRightTop, 0, width, width);
	pPoly->addVertexAt(3, ptLeftTop, 0, width, width);
	pPoly->setClosed(Adesk::kTrue);
	// 将多段线添加到模型空间
	CRxDbObjectId polyId;
	polyId = CCreateEnts::AddToModelSpace(pPoly);
	return polyId;
}


//创建圆弧的函数，输入参数包括圆心、半径、起始角度、终止角度和线宽
CRxDbObjectId CCreateEnts::CreatePolyCircle(CRxGePoint2d ptCenter, double radius, double width)
{
	// 计算顶点的位置
	CRxGePoint2d pt1, pt2, pt3;
	pt1.x = ptCenter.x + radius;
	pt1.y = ptCenter.y;
	pt2.x = ptCenter.x - radius;
	pt2.y = ptCenter.y;
	pt3.x = ptCenter.x + radius;
	pt3.y = ptCenter.y;
	// 创建多段线
	CRxDbPolyline *pPoly = new CRxDbPolyline();
	pPoly->addVertexAt(0, pt1, 1, width, width);
	pPoly->addVertexAt(1, pt2, 1, width, width);
	pPoly->addVertexAt(2, pt3, 1, width, width);
	pPoly->setClosed(Adesk::kTrue);
	// 将多段线添加到模型空间
	CRxDbObjectId polyId;
	polyId = CCreateEnts::AddToModelSpace(pPoly);
	return polyId;
}


//创建圆弧的函数，输入参数包括圆心、半径、起始角度、终止角度和线宽，其实现代码为：
CRxDbObjectId CCreateEnts::CreatePolyArc(CRxGePoint2d ptCenter, double radius,double angleStart, double angleEnd, double width)
{
	// 计算顶点的位置
	CRxGePoint2d pt1, pt2;
	pt1.x = ptCenter.x + radius * cos(angleStart);
	pt1.y = ptCenter.y + radius * sin(angleStart);
	pt2.x = ptCenter.x + radius * cos(angleEnd);
	pt2.y = ptCenter.y + radius * sin(angleEnd);
	// 创建多段线
	CRxDbPolyline *pPoly = new CRxDbPolyline();
	pPoly->addVertexAt(0, pt1, tan((angleEnd - angleStart) / 4), width,
		width);
	pPoly->addVertexAt(1, pt2, 0, width, width);
	// 将多段线添加到模型空间
	CRxDbObjectId polyId;
	polyId = CCreateEnts::AddToModelSpace(pPoly);
	return polyId;
}