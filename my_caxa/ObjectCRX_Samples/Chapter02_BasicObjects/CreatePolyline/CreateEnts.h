#pragma once
#include "gept2dar.h"
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CCreateEnts::CreatePolyline(CRxGePoint2dArray points,double width);
	static CRxDbObjectId CCreateEnts::CreatePolyline(CRxGePoint2d ptStart,CRxGePoint2d ptEnd, double width);
	static CRxDbObjectId CCreateEnts::CreatePolygon(CRxGePoint2d ptCenter, int number,double radius, double rotation, double width);
	static CRxDbObjectId CCreateEnts::CreateRectangle(CRxGePoint2d pt1, CRxGePoint2d pt2,double width);
	static CRxDbObjectId CCreateEnts::CreatePolyCircle(CRxGePoint2d ptCenter, double radius, double width);
	static CRxDbObjectId CCreateEnts::CreatePolyArc(CRxGePoint2d ptCenter, double radius,double angleStart, double angleEnd, double width);
};

