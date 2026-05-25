#pragma once
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::CreateHatch(CRxDbObjectIdArray objIds,const CxCHAR* patName, bool bAssociative);
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
};

