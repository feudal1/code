// GrReadEntryPoint.cpp : CGrReadEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxedcds.h"
#include "dbents.h"
#include "dbdim.h"
#include "cdscodes.h"
#include "CreateEnts.h"
#include "geassign.h"
#include "crxedcds.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXAddDimension()
{
	// 提示用户选择圆弧
	crx_name en;
	crx_point pt;
	if (crxedEntSel(_T("选择所要标注的圆弧:"), en, pt) != RTNORM)
		return;
	// 获得选择对象的指针
	CRxDbObjectId arcId;
	CDraft::ErrorStatus es = crxdbGetObjectId(arcId, en);
	if (es != CDraft::eOk)
		return;
 	CRxDbEntity *pEnt;
 	es = crxdbOpenCRxDbEntity(pEnt, arcId, CRxDb::kForRead);
 	// 判断选择的对象是否是圆弧
 	if (!pEnt->isKindOf(CRxDbArc::desc()))
 	{
 		pEnt->close();
 		return;
 	}
 	CRxDbArc *pArc = CRxDbArc::cast(pEnt);
 	// 获得圆弧的特征点位置
 	CRxGePoint3d ptCenter, ptStart, ptEnd, ptMiddle;
 	ptCenter = pArc->center();
 	es = pArc->getStartPoint(ptStart);
 	es = pArc->getEndPoint(ptEnd);
 	double length;
 	es = pArc->getDistAtPoint(ptEnd, length);
 	es = pArc->getPointAtDist(length / 2, ptMiddle);
 	pEnt->close();
 	// 创建三点角度标注
 	CString strLength;
 	strLength.Format(_T("%.2f"), length);
 	CRxDbObjectId dimId;
 	dimId = CCreateEnts::CreateDim3PtAngular(ptCenter, ptStart, ptEnd, ptMiddle, strLength);
 	// 拖动鼠标改变标注文字的位置
 	CRxGePoint3d ptText;
 	int track = 1, type; //track=1
 	struct resbuf result; // 保存鼠标拖动时的动态坐标
 	while (track > 0)
 	{
 		crxedGrRead(track, &type, &result); // 追踪光标移动
 		ptText[X] = result.resval.rpoint[X];
 		ptText[Y] = result.resval.rpoint[Y];
 		// 设置拖动位置为标注文本的插入点
 		crxdbOpenCRxDbEntity(pEnt, dimId, CRxDb::kForWrite);
 		if (pEnt->isKindOf(CRxDb3PointAngularDimension::desc()))
 		{
 			CRxDb3PointAngularDimension *pDim;
 			pDim = CRxDb3PointAngularDimension::cast(pEnt);
 			if (pDim != NULL)
 			{
 				pDim->setTextPosition(ptText);
 			}
 		}
 		pEnt->close();
 		if (type == 3) // 如果用户按下了鼠标左键
 		{
 			track = 0;
 		}
 	}
}

void CRXMoveText()
{
	crx_name entName;
	crx_point ptPick, ptBase;
	if (crxedEntSel(_T("\n选择所要移动的文字："), entName, ptPick) !=RTNORM)
	{
		return;
	}
	CRxDbObjectId txtId;
	CRxDbText *pText = NULL;
	CRxDbEntity *pEnt = NULL;
	CDraft::ErrorStatus es = crxdbGetObjectId(txtId, entName);
	if (es != CDraft::eOk)
	{
		return;
	}
	CRxGePoint3d ptInsertOld(0, 0, 0);
	crxdbOpenObject(pEnt, txtId, CRxDb::kForWrite);
	if (pEnt->isKindOf(CRxDbText::desc()))
	{
		pText = CRxDbText::cast(pEnt);
		if (pText != NULL)
		{
			ptInsertOld = pText->position();
		}
	}
	pEnt->close();
	if (crxedGetPoint(NULL,_T("\n选择基点："), ptBase) != RTNORM)
	{
		return;
	}
	crxedPrompt(_T("\n选择第二点："));
	CRxGePoint3d ptInsertNew(0, 0, 0);
	CRxGePoint3d ptPick3d = asPnt3d(ptBase);
	// 鼠标拖动部分
	int track = 1, type; 
	struct resbuf result; // 保存鼠标拖动时的动态坐标
	while (track > 0)
	{
		crxedGrRead(track, &type, &result); // 追踪光标移动
		ptInsertNew[X] = result.resval.rpoint[X] - ptPick3d[X] +
			ptInsertOld[X];
		ptInsertNew[Y] = result.resval.rpoint[Y] - ptPick3d[Y] +
			ptInsertOld[Y];
		// 设置拖动位置为直线的终点坐标
		crxdbOpenObject(pEnt, txtId, CRxDb::kForWrite);
		if (pEnt->isKindOf(CRxDbText::desc()))
		{
			pText = CRxDbText::cast(pEnt);
			if (pText != NULL)
			{
				pText->setPosition(ptInsertNew);
			}
		}
		pEnt->close();
		if (type == 3) // 如果用户按下了鼠标左键
		{
			track = 0;
		}
	}

}
//-----------------------------------------------------------------------------
//----- CGrReadEntryPoint
class CGrReadApp:public AcRxArxApp
{
public:
	CGrReadApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateEnts"),_T("GAddDimension"),_T("ceadddimension"),CRX_CMD_MODAL,&CRXAddDimension);
		crxedRegCmds->addCommand(_T("MoveText"),_T("GMoveText"),_T("LMoveText"),CRX_CMD_MODAL,&CRXMoveText); 
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateEnts"));
		crxedRegCmds->removeGroup(_T("MoveText"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CGrReadApp)