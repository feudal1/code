#include "StdAfx.h"
#include "CreateEnts.h"
#include "Calculation.h"
#include "dbhatch.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "dbdim.h"
#include "dbents.h"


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

//创建对齐标注
CRxDbObjectId CCreateEnts::CreateDimAligned(const CRxGePoint3d& pt1,const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine,const CxCHAR* dimText, CRxDbObjectId dimStyle)
{
	CRxDbAlignedDimension *pDim = new CRxDbAlignedDimension(pt1, pt2,ptLine, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//标注文字位置的偏移量
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimAligned(const CRxGePoint3d& pt1,const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine,const CRxGeVector3d& vecOffset,const CxCHAR* dimText)
{
	CRxDbAlignedDimension *pDim = new CRxDbAlignedDimension(pt1, pt2,ptLine, dimText, CRxDbObjectId::kNull);
	CRxDbObjectId dimensionId;
	dimensionId = CCreateEnts::AddToModelSpace(pDim);
	// 打开已经创建的标注，对文字的位置进行修改
	CRxDbEntity *pEnt;
	CDraft::ErrorStatus es;
	es = crxdbOpenCRxDbEntity(pEnt, dimensionId, CRxDb::kForWrite);
	CRxDbAlignedDimension *pDimension =CRxDbAlignedDimension::cast(pEnt);
	if (pDimension != NULL)
	{
		// 移动文字位置前，需先指定尺寸线的变化情况（这里指定为：
		// 尺寸线不动，在文字和尺寸线之间加箭头）
		pDimension->setDimtmove(1);
		// 根据偏移向量修正文字插入点的位置
		CRxGePoint3d ptText = pDimension->textPosition();
		ptText = ptText + vecOffset;
		pDimension->setTextPosition(ptText);
	}
	pEnt->close();
	return dimensionId;
}

//创建一个新函数CreateDimRotated，用于添加转角标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimRotated(const CRxGePoint3d& pt1, const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine, double rotation, const CxCHAR* dimText,CRxDbObjectId dimStyle)
{
	CRxDbRotatedDimension *pDim = new
		CRxDbRotatedDimension(rotation,pt1, pt2, ptLine, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//创建一个新函数CreateDimRadial，用于创建半径标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimRadial(const CRxGePoint3d& ptCenter, const CRxGePoint3d& ptChord, double leaderLength, const CxCHAR* dimText, CRxDbObjectId dimStyle)
{
	CRxDbRadialDimension *pDim = new CRxDbRadialDimension(ptCenter,ptChord, leaderLength, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//根据圆心、半径、标注尺寸线的旋转角度和引线长度来创建半径标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimRadial(const CRxGePoint3d& ptCenter, double radius, double angle, double leaderLength)
{
	CRxGePoint3d ptChord = CCalculation::PolarPoint(ptCenter, angle, radius);
	return CCreateEnts::CreateDimRadial(ptCenter, ptChord,leaderLength);
}

//用于创建直径标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimDiametric(const CRxGePoint3d& ptChord1,const CRxGePoint3d& ptChord2, double leaderLength,const CxCHAR* dimText, CRxDbObjectId dimStyle)
{
	CRxDbDiametricDimension *pDim = new CRxDbDiametricDimension(ptChord1,ptChord2, leaderLength, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

CRxDbObjectId CCreateEnts::CreateLine(CRxGePoint3d pt1, CRxGePoint3d pt2)
{
	CRxDbLine *pLine = new CRxDbLine(pt1, pt2);
	return CCreateEnts::AddToModelSpace(pLine);
}

//根据圆心、半径、标注尺寸线的旋转角度和引线长度来创建直径标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimDiametric(const CRxGePoint3d& ptCenter,double radius, double angle, double leaderLength)
{
	// 计算标注通过点的位置
	CRxGePoint3d ptChord1, ptChord2;
	ptChord1 = CCalculation::PolarPoint(ptCenter, angle, radius);
	ptChord2 = CCalculation::PolarPoint(ptCenter,angle + CCalculation::PI(), radius);
	return CCreateEnts::CreateDimDiametric(ptChord1, ptChord2,leaderLength);
}

//根据两条直线的关系来创建角度标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDim2LineAngular(const CRxGePoint3d& ptStart1,
	const CRxGePoint3d& ptEnd1, const CRxGePoint3d& ptStart2,
	const CRxGePoint3d& ptEnd2, const CRxGePoint3d& ptArc,
	const CxCHAR* dimText, CRxDbObjectId dimStyle)
{
	CRxDb2LineAngularDimension *pDim = new
		CRxDb2LineAngularDimension(
		ptStart1, ptEnd1, ptStart2, ptEnd2, ptArc, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//根据顶点、起始点、终止点和标注尺寸线通过点来创建角度标注：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDim3PtAngular(const CRxGePoint3d& ptCenter,
	const CRxGePoint3d& ptEnd1, const CRxGePoint3d& ptEnd2,
	const CRxGePoint3d& ptArc, const CxCHAR* dimText,
	CRxDbObjectId dimStyle)
{
	CRxDb3PointAngularDimension *pDim = new
		CRxDb3PointAngularDimension(
		ptCenter, ptEnd1, ptEnd2, ptArc, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//创建坐标标注，直接封装了类的构造函数，其实现代码为：
// 实现部分
CRxDbObjectId CCreateEnts::CreateDimOrdinate(Adesk::Boolean xAxis,const CRxGePoint3d& ptStart, const CRxGePoint3d& ptEnd,const CxCHAR* dimText,CRxDbObjectId dimStyle)
{
	CRxDbOrdinateDimension *pDim = new CRxDbOrdinateDimension(xAxis,ptStart, ptEnd, dimText, dimStyle);
	return CCreateEnts::AddToModelSpace(pDim);
}

//创建一个点的X、Y 坐标标注：
// 实现部分
CRxDbObjectIdArray CCreateEnts::CreateDimOrdinate(const CRxGePoint3d& ptDef,
	const CRxGePoint3d& ptTextX, const CRxGePoint3d& ptTextY)
{
	CRxDbObjectId dimId;
	CRxDbObjectIdArray dimIds;
	dimId = CCreateEnts::CreateDimOrdinate(CAXA::kTrue, ptDef,ptTextX);
	dimIds.append(dimId);
	dimId = CCreateEnts::CreateDimOrdinate(CAXA::kFalse, ptDef,ptTextY);
	dimIds.append(dimId);
	return dimIds;
}

//根据点的偏移位置来创建坐标标注：
// 实现部分
CRxDbObjectIdArray CCreateEnts::CreateDimOrdinate(const CRxGePoint3d& ptDef, const CRxGeVector3d& vecOffsetX, const CRxGeVector3d& vecOffsetY)
{
	CRxGePoint3d ptTextX = ptDef + vecOffsetX;
	CRxGePoint3d ptTextY = ptDef + vecOffsetY;
	return CCreateEnts::CreateDimOrdinate(ptDef, ptTextX, ptTextY);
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