#pragma once
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CreateText(const CRxGePoint3d& ptInsert,
		const CxCHAR* text, CRxDbObjectId style = CRxDbObjectId::kNull,
		double height = 2.5, double rotation = 0);
	static CRxDbObjectId CreateMText(const CRxGePoint3d& ptInsert,
		const CxCHAR* text, CRxDbObjectId style = CRxDbObjectId::kNull,
		double height = 2.5, double width = 10);
};

