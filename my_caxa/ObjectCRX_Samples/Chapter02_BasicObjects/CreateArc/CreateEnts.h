#pragma once
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint3d ptCenter, CRxGeVector3d vec,double radius, double startAngle, double endAngle);
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptCenter, double radius, double startAngle, double endAngle);
	static CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptStart, CRxGePoint2d ptOnArc,CRxGePoint2d ptEnd);
	static CRxDbObjectId CCreateEnts::CreateArcSCE(CRxGePoint2d ptStart, CRxGePoint2d ptCenter,CRxGePoint2d ptEnd);
	static CRxDbObjectId CCreateEnts::CreateArc(CRxGePoint2d ptStart, CRxGePoint2d ptCenter,double angle);
};

