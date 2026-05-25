// Hello1EntryPoint.cpp : CHello1EntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


CRxDbObjectId AddToModelSpace(CRxDbEntity *pEnt)
{
	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将AcDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pEnt);


	// 关闭图形数据库的各种对象
	pEnt->close();
	pBlockTable->close();
	pBlockTableRecord->close();

	return lineId;
}


void CRXAddPoly()
{
	int colorIndex = 5; // 颜色索引值
	crx_real width = 2; // 多段线的线宽
	int index = 2; // 当前输入点的次数
	crx_point ptStart; // 起点
	// 提示用户输入起点
	if (crxedGetPoint(NULL, _T("\n输入第一点:"), ptStart) != RTNORM)
		return;
	crx_point ptPrevious, ptCurrent; // 前一个参考点，当前拾取的点
	crxdbPointSet(ptStart, ptPrevious);
	CRxDbObjectId polyId; // 多段线的ID
	// 输入第二点
	crxedInitGet(NULL, _T("O"));
	int rc = crxedGetPoint(ptPrevious,
		_T("\n输入下一点 <完成(O)>:"), ptCurrent);
	while (RTNORM == rc || RTKWORD == rc)
	{
		if (rc == RTKWORD) // 如果用户输入了关键字
		{
			CxCHAR kword[20];
			if (crxedGetInput(kword) != RTNORM)
				return;

			else if (_tcscmp(kword, _T("O")) == 0)
			{
				return;
			}

		 
			else
			{
				crxutPrintf(_T("\n无效的关键字."));
			}
		}
		else if (rc == RTNORM) // 用户输入了点
		{
			if (index == 2)
			{
				// 创建多段线
				CRxDbPolyline *pPoly = new CRxDbPolyline();
				CRxGePoint2d ptGe1, ptGe2; // 两个节点
				ptGe1[X] = ptPrevious[X];
				ptGe1[Y] = ptPrevious[Y];
				ptGe2[X] = ptCurrent[X];
				ptGe2[Y] = ptCurrent[Y];
				pPoly->addVertexAt(0, ptGe1);
				pPoly->addVertexAt(1, ptGe2);

				// 修改多段线的颜色和线宽
				pPoly->setConstantWidth(width);
				pPoly->setColorIndex(colorIndex);

				// 添加到模型空间
				polyId = AddToModelSpace(pPoly);
			}
			else if (index > 2)
			{
				// 修改多段线，添加最后一个顶点
				CRxDbPolyline *pPoly;
				crxdbOpenObject(pPoly, polyId, CRxDb::kForWrite);
				CRxGePoint2d ptGe; // 增加的节点
				ptGe[X] = ptCurrent[X];
				ptGe[Y] = ptCurrent[Y];
				pPoly->addVertexAt(index - 1, ptGe);

				//{{{ chenliao 2013/4/18 bug:没有以下代码线宽会变成默认值
				// 修改多段线的线宽
				pPoly->setConstantWidth(width);
				//}}} chenliao 2013/4/18

				pPoly->close();
			}
			index++;
			crxdbPointSet(ptCurrent, ptPrevious);
		}
		// 提示用户输入新的节点
		crxedInitGet(NULL, _T("O"));
		rc = crxedGetPoint(ptPrevious,
			_T("\n输入下一点 <完成(O)>:"), ptCurrent);
	}
}

//-----------------------------------------------------------------------------
//----- CHello1EntryPoint
class CHello1App:public AcRxArxApp
{
public:
	CHello1App():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("AddPolyDynamic"),_T("AddPolyDynamic"),_T("AddPolyDynamic"),CRX_CMD_MODAL,&CRXAddPoly);


		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("AddPoly"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHello1App)