// CrxQueryCGEntryPoint.cpp : CCrxQueryCGEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxed.h"
#include "crxedcds.h"
#include "dbcurve.h"
#include "cdscodes.h"
#include "dbapserv.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")
void CRXQueryCG()
{
	while(1)
	{
		crx_point pt;
		crx_name sset;
		//链拾取曲线集
		acedGetChain(NULL,sset,pt);
		//拾取的曲线个数
		long nLen = 0;
		int nRes = acedSSLength(sset,&nLen);
		if(nRes != RTNORM)
		{
			return;
		}

		//把曲线分别添加到数组中
		AcDbVoidPtrArray spLoopArray;
		for(int i=0;i < nLen;i++)
		{
			ads_name ent;
			acedSSName(sset, i, ent);
			AcDbObjectId objId;
			Acad::ErrorStatus es = acdbGetObjectId(objId, ent);
			if (Acad::eOk != es)
			{
				return;
			}

			AcDbEntity *pEnt = NULL;
			es = acdbOpenAcDbEntity(pEnt,objId,AcDb::kForRead);
			if (es != Acad::eOk)
			{
				return ;
			}
			
			//动态识别判断是否是曲线
			if (pEnt->isKindOf(AcDbCurve::desc()))
			{
				AcDbCurve *pCrv = (AcDbCurve*)pEnt;
				if (pCrv != NULL)
				{
					spLoopArray.append(pCrv);
				}
			}

			//取消高亮
			pEnt->unhighlight();

		}
		acedSSFree(sset);//释放链拾取的选择集

		//调用封装的getLoopCG方法计算重心
		crx_point result;
		bool ret =getLoopCG(spLoopArray,result);
		if (ret)
		{

			//把重心的点添加到模型空间中
			CRxGePoint3d pt(result[0],result[1], 0);
			CRxDbPoint *pCGPt = new CRxDbPoint(pt);

			// 获得指向块表的指针
			CRxDbBlockTable *pBlockTable;
			crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);

			// 获得指向特定的块表记录（模型空间）的指针
			CRxDbBlockTableRecord *pBlockTableRecord;
			pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

			// 将CRxDbPoint类的对象添加到块表记录中
			CRxDbObjectId ptId;
			pBlockTableRecord->appendAcDbEntity(ptId, pCGPt);

			// 关闭图形数据库的各种对象
			pBlockTable->close();
			pBlockTableRecord->close();
			pCGPt->close();

			//对话框显示出重心的值
			CString StrX,StrY,sPrompt;
			sPrompt.Format(_T("链拾取的%d条曲线组成的封闭区域的重心为："),nLen);
			StrX.Format(_T("X = %f"),result[0]);
			StrY.Format(_T(",Y = %f"),result[1]);
			sPrompt = sPrompt + StrX + StrY;
			AfxMessageBox(sPrompt);

			break;
		}
		else
		{
			//计算重心不成功，提示重新拾取
			CString sPrompt;
			sPrompt.Format( _T("链拾取的%d条曲线不能构成首尾连接的封闭区域，无法计算出重心，请重新拾取！"),nLen);
			AfxMessageBox(sPrompt);
		}
	}

	return;

}
//-----------------------------------------------------------------------------
//----- CCrxQueryCGEntryPoint
class CCrxQueryCGApp:public AcRxArxApp
{
public:
	CCrxQueryCGApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here

		crxedRegCmds->addCommand(_T("QueryCG"),_T("GQueryCG"),_T("LQueryCG"),ACRX_CMD_MODAL,&CRXQueryCG);//注册查询重心命令

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("QueryCG"));//注销查询重心命令
		
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCrxQueryCGApp)