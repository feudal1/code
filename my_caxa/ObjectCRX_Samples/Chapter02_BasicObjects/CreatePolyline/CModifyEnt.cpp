#include "StdAfx.h"
#include "CModifyEnt.h"
#include "gepnt2d.h"
#include "gemat3d.h"
#include "Calculation.h"


CCModifyEnt::CCModifyEnt(void)
{
}


CCModifyEnt::~CCModifyEnt(void)
{
}

//按照指定的角度旋转实体
CDraft::ErrorStatus CCModifyEnt::Rotate(CRxDbObjectId entId, CRxGePoint2d ptBase, double rotation)
{
	CRxGeMatrix3d xform;
	CRxGeVector3d vec(0, 0, 1);
	xform.setToRotation(rotation, vec, CCalculation::Pt2dTo3d(ptBase));
	CRxDbEntity *pEnt;
	CDraft::ErrorStatus es = crxdbOpenObject(pEnt, entId, CRxDb::kForWrite,false);
	pEnt->transformBy(xform);
	pEnt->close();
	return es;
}

CDraft::ErrorStatus CCModifyEnt::Move(CRxDbObjectId entId, CRxGePoint3d ptBase,CRxGePoint3d ptDest)
{
	// 设置变换矩阵的参数
	CRxGeMatrix3d xform;
	CRxGeVector3d vec(ptDest.x - ptBase.x, ptDest.y - ptBase.y,
		ptDest.z - ptBase.z);
	xform.setToTranslation(vec);
	CRxDbEntity *pEnt;
	CDraft::ErrorStatus es = crxdbOpenObject(pEnt, entId, CRxDb::kForWrite,false);
	pEnt->transformBy(xform);
	pEnt->close();
	return es;
}


CDraft::ErrorStatus CCModifyEnt::Scale(CRxDbObjectId entId,CRxGePoint3d ptBase, double scaleFactor)
{
	// 设置变换矩阵的参数
	CRxGeMatrix3d xform;
	xform.setToScaling(scaleFactor, ptBase);
	CRxDbEntity *pEnt;
	CDraft::ErrorStatus es = acdbOpenObject(pEnt, entId, CRxDb::kForWrite,false);
	pEnt->transformBy(xform);
	pEnt->close();
	return es;
}