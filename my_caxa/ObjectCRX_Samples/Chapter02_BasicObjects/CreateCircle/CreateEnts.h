#pragma once
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter,CRxGeVector3d vec, double radius);
	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter, double radius);
	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint2d pt1, CRxGePoint2d pt2);
	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint2d pt1, CRxGePoint2d pt2,CRxGePoint2d pt3);
};

