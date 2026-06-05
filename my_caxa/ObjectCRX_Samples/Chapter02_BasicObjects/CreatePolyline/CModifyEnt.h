#pragma once
class CCModifyEnt
{
public:
	CCModifyEnt(void);
	~CCModifyEnt(void);
public:
	static CDraft::ErrorStatus CCModifyEnt::Rotate(CRxDbObjectId entId, CRxGePoint2d ptBase, double rotation);
	static CDraft::ErrorStatus CCModifyEnt::Move(CRxDbObjectId entId, CRxGePoint3d ptBase,CRxGePoint3d ptDest);
	static CDraft::ErrorStatus CCModifyEnt::Scale(CRxDbObjectId entId,CRxGePoint3d ptBase, double scaleFactor);
};

