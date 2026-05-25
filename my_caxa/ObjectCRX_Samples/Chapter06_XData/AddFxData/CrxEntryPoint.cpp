// AddFxDataEntryPoint.cpp : CAddFxDataEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "DiaAddFxData.h"
#include "DiaFxDataInfo.h"

#define xDataName _T("XData")

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXAddFxData()
{
	crx_name en;
	crx_point pt;
	DiaFxDataInfo diaFxdatainfo;
	diaFxdatainfo.m_vecData.clear();
	if (crxedEntSel(_T("\n选择所要查看or添加扩展数据的实体："), en, pt) != RTNORM)
	{
		return;
	}

	//获取实体对象的ID
	CRxDbObjectId entId;
	CDraft::ErrorStatus es = crxdbGetObjectId(entId, en);
	// 打开图形对象，查看是否包含扩展数据
	CRxDbEntity *pEnt;
	crxdbOpenCRxDbEntity(pEnt, entId, CRxDb::kForRead);
	struct resbuf *pRb;
	pRb = pEnt->xData(_T("XData"));

	if (pRb != NULL)
	{
		// 在命令行显示所有的扩展数据
		struct resbuf *pTemp;
		pTemp = pRb;
		// 首先要跳过应用程序的名称这一项
		pTemp = pTemp->rbnext;
		while(pTemp)
		{
			FxData fxdata;
			if (CRxDb::kDxfXdAsciiString == pTemp->restype)
			{
				fxdata.dataType = DATATYPE_STR;
				fxdata.strValue = pTemp->resval.rstring;
				diaFxdatainfo.m_vecData.push_back(fxdata);

			}
			else if(CRxDb::kDxfXdInteger32 == pTemp->restype)
			{
				fxdata.dataType = DATATYPE_INT;
				fxdata.nValue = pTemp->resval.rint;
				diaFxdatainfo.m_vecData.push_back(fxdata);
			}
			else if (CRxDb::kDxfXdReal == pTemp->restype)
			{
				fxdata.dataType = DATATYPE_DOUBLE;
				fxdata.dValue = pTemp->resval.rreal;
				diaFxdatainfo.m_vecData.push_back(fxdata);
			}
			else if (CRxDb::kDxfXdWorldXCoord == pTemp->restype)
			{
				fxdata.dataType = DATATYPE_PT;
				fxdata.ptValue.x = pTemp->resval.rpoint[X];
				fxdata.ptValue.y = pTemp->resval.rpoint[Y];
				fxdata.ptValue.z = pTemp->resval.rpoint[Z];
				diaFxdatainfo.m_vecData.push_back(fxdata);
			}
			else
			{

			}
			pTemp = pTemp->rbnext;
		}
	}

	if (IDOK == diaFxdatainfo.DoModal())
	{
		crxutRelRb(pRb);
		pRb = crxutNewRb( CRxDb::kDxfRegAppName );
		pRb->resval.rstring = new TCHAR[ _tcslen( _T("XData") ) + 1 ];
		_tcscpy_s( pRb->resval.rstring, _tcslen( _T("XData") ) + 1, _T("XData"));
		resbuf* pCur = NULL;
		resbuf* pNext = pRb;
		pNext->rbnext = NULL;
		for (int i=0; i<diaFxdatainfo.m_vecData.size(); i++)
		{
			switch(diaFxdatainfo.m_vecData[i].dataType)
			{
			case DATATYPE_STR:
				pCur = crxutNewRb( CRxDb::kDxfXdAsciiString );
				pCur->resval.rstring = new TCHAR[ _tcslen( diaFxdatainfo.m_vecData[i].strValue.GetString() ) + 1 ];
				_tcscpy_s( pCur->resval.rstring, _tcslen( diaFxdatainfo.m_vecData[i].strValue.GetString() ) + 1, diaFxdatainfo.m_vecData[i].strValue.GetString());
				pNext->rbnext = pCur;
				pNext = pCur;
				pNext->rbnext = NULL;
				break;
			case DATATYPE_INT:
				pCur = crxutNewRb( CRxDb::kDxfXdInteger32 );
				pCur->resval.rlong = diaFxdatainfo.m_vecData[i].nValue;
				pNext->rbnext = pCur;
				pNext = pCur;
				pNext->rbnext = NULL;
				break;
			case DATATYPE_DOUBLE:
				pCur = crxutNewRb( CRxDb::kDxfXdReal );
				pCur->resval.rreal = diaFxdatainfo.m_vecData[i].dValue;
				pNext->rbnext = pCur;
				pNext = pCur;
				pNext->rbnext = NULL;
				break;
			case DATATYPE_PT:
				pCur = crxutNewRb( CRxDb::kDxfXdWorldXCoord );
				pCur->resval.rpoint[0] = diaFxdatainfo.m_vecData[i].ptValue.x;
				pCur->resval.rpoint[1] = diaFxdatainfo.m_vecData[i].ptValue.y;
				pCur->resval.rpoint[2] = diaFxdatainfo.m_vecData[i].ptValue.z;
				pNext->rbnext = pCur;
				pNext = pCur;
				pNext->rbnext = NULL;
				break;
			default:
				return;
				break;

			}
		}

		pEnt->setXData(pRb);
		crxutRelRb(pRb);
	}

	pEnt->close();
}
//-----------------------------------------------------------------------------
//----- CAddFxDataEntryPoint
class CAddFxDataApp:public AcRxArxApp
{
public:
	CAddFxDataApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("AddFxData"),_T("GAddFxData"),_T("LAddFxData"),CRX_CMD_MODAL,&CRXAddFxData);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("AddFxData"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CAddFxDataApp)