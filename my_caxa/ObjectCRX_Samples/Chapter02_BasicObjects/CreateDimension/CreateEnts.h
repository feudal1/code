#pragma once
class CCreateEnts
{
public:
	CCreateEnts(void);
	~CCreateEnts(void);
public:
	static CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt);
	static CRxDbObjectId CreateDimAligned(const CRxGePoint3d& pt1,
		const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);
	static CRxDbObjectId CreateDimAligned(const CRxGePoint3d& pt1,
		const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine,
		const CRxGeVector3d& vecOffset = CRxGeVector3d::kIdentity,
		const CxCHAR* dimText = NULL);
	static CRxDbObjectId CreateDimRotated(const CRxGePoint3d& pt1,
		const CRxGePoint3d& pt2, const CRxGePoint3d& ptLine,
		double rotation, const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);
	static CRxDbObjectId CreateDimRadial(const CRxGePoint3d& ptCenter,
		const CRxGePoint3d& ptChord, double leaderLength,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);
	static CRxDbObjectId CreateDimRadial(const CRxGePoint3d& ptCenter,
		double radius, double angle, double leaderLength = 5);
	// ÉùÃ÷²¿·Ö
	static CRxDbObjectId CreateDimDiametric(const CRxGePoint3d& ptChord1,
		const CRxGePoint3d& ptChord2, double leaderLength,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);
	static CRxDbObjectId CreateDimDiametric(const CRxGePoint3d& ptCenter,
		double radius, double angle, double leaderLength = 5);
	static CRxDbObjectId CreateDim2LineAngular(const CRxGePoint3d& ptStart1,
		const CRxGePoint3d& ptEnd1, const CRxGePoint3d& ptStart2,
		const CRxGePoint3d& ptEnd2, const CRxGePoint3d& ptArc,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);


	static CRxDbObjectId CreateDim3PtAngular(const CRxGePoint3d& ptCenter,
		const CRxGePoint3d& ptEnd1, const CRxGePoint3d& ptEnd2,
		const CRxGePoint3d& ptArc,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);

	static CRxDbObjectId CreateDimOrdinate(CAXA::Boolean xAxis,
		const CRxGePoint3d& ptStart, const CRxGePoint3d& ptEnd,
		const CxCHAR* dimText = NULL,
		CRxDbObjectId dimStyle = CRxDbObjectId::kNull);

	static CRxDbObjectIdArray CreateDimOrdinate(const CRxGePoint3d& ptDef,
		const CRxGePoint3d& ptTextX, const CRxGePoint3d& ptTextY);

	static CRxDbObjectIdArray CreateDimOrdinate(const CRxGePoint3d& ptDef,
		const CRxGeVector3d& vecOffsetX, const CRxGeVector3d&
		vecOffsetY);
	static CRxDbObjectId CCreateEnts::CreateLine(CRxGePoint3d pt1, CRxGePoint3d pt2);

	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter, double radius);

	static CRxDbObjectId CCreateEnts::CreateCircle(CRxGePoint3d ptCenter,CRxGeVector3d vec, double radius);
};

