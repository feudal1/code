// GetBlkRefAttibuteEntryPoint.cpp : CGetBlkRefAttibuteEntryPoint 

#include "stdafx.h"
#include "resource.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void CRxGetAttibute()
{
	// 获得用户输入的块定义名称
	CxCHAR blkName[40];
	if (crxedGetStringB(CAXA::kFalse, _T("\n输入图块的名称："), blkName, _countof(blkName)) !=RTNORM)
	{
		return;
	}
	// 获得当前数据库的块表
	CRxDbBlockTable *pBlkTbl;
	crxdbHostApplicationServices()->workingDatabase()->getBlockTable(pBlkTbl, CRxDb::kForWrite);
	// 查找用户指定的块定义是否存在
	CString strBlkDef;
	strBlkDef.Format(_T("%s"), blkName);
	if (!pBlkTbl->has(strBlkDef))
	{
		crxutPrintf(_T("\n当前图形中未包含指定名称的块定义！"));
		pBlkTbl->close();
		return;
	}

	CxCHAR attiName[40];
	if (crxedGetStringB(CAXA::kFalse, _T("\n输入属性名称："), attiName, _countof(attiName)) !=RTNORM)
	{
		return;
	}
	CString strAttiName;
	strAttiName.Format(_T("%s"), attiName);

	// 获得模型空间的块表记录
	CRxDbBlockTableRecord *pBlkTblRecord;
	pBlkTbl->getAt(CRXDB_MODEL_SPACE, pBlkTblRecord,CRxDb::kForRead);
	pBlkTbl->close();
	// 创建块表记录遍历器
	CRxDbBlockTableRecordIterator *pBTRItr; // 块表记录遍历器

	pBlkTblRecord->newIterator(pBTRItr,true,true);
	CRxDbEntity *pDbEnt; // 遍历的临时实体指针

	for ( ; !pBTRItr->done(); pBTRItr->step())
	{
		// 利用遍历器获得每一个实体
		pBTRItr->getEntity(pDbEnt, CRxDb::kForWrite);

		// 是否是块引用
		CRxDbBlockReference* crxBlkRef = CRxDbBlockReference::cast(pDbEnt);
		if (crxBlkRef != NULL)
		{
			CRxDbObjectIterator* pObjIter = crxBlkRef->attributeIterator();
			if ( NULL == pObjIter )
			{
				continue;
			}
			
			for ( ; !pObjIter->done();pObjIter->step())
			{
				CRxDbAttribute *pAtti = (CRxDbAttribute *)pObjIter->entity();
				if (pAtti == NULL)
				{
					continue;
				}
				CxCHAR *pStrName;
				pStrName = pAtti->tag();
				CString strName;
				strName.Format(_T("%s"), pStrName);
				CxCHAR *pStrText;
				pStrText = pAtti->textString();

				if ( strName == strAttiName)
				{
					CString strAttiVal;
					strAttiVal.Format(_T("%s"), pStrText);
					crxutPrintf(strAttiVal);
					continue;
				}
				
			}

		}
		// 注意需要关闭实体
		pDbEnt->close();
	}
	delete pBTRItr; // 遍历器使用完毕之后一定要删除！
	pBlkTblRecord->close();

}
//-----------------------------------------------------------------------------
//----- CGetBlkRefAttibuteEntryPoint
class CGetBlkRefAttibuteApp:public AcRxArxApp
{
public:
	CGetBlkRefAttibuteApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CrxBlk"),_T("GGetAttibute"),_T("getattibute"),CRX_CMD_MODAL,&CRxGetAttibute);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CrxBlk"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CGetBlkRefAttibuteApp)