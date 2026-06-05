#pragma once
class CreateEnts
{
public:
	CreateEnts(void);
	~CreateEnts(void);
public:
	static CRxDbObjectId CreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CreateEnts::CreateEllipse(CRxGePoint3d ptCenter,CRxGeVector3d vecNormal, CRxGeVector3d majorAxis, double ratio);
	static CRxDbObjectId CreateEnts::CreateEllipse(CRxGePoint2d pt1, CRxGePoint2d pt2);
	static CRxDbObjectId CreateEnts::CreateSpline(const CRxGePoint3dArray& points,int order = 4, double fitTolerance = 0.0);
	static CRxDbObjectId CreateEnts::CreateSpline(const CRxGePoint3dArray& points,const CRxGeVector3d& startTangent, const CRxGeVector3d& endTangent,int order = 4, double fitTolerance = 0.0);
};

